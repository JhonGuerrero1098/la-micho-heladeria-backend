using FerreteriaAPI.Models;
using FerreteriaAPI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Cuentas abiertas del POS (mesas / pedidos que se cobran al final).
// - Mientras la cuenta está abierta solo se VALIDA el stock; no se descuenta.
// - "Generar Pago" crea la venta definitiva (ventas + detalleventa), descuenta el stock y cierra la
//   cuenta, todo en una sola transacción.
// - Todas las cuentas y sus ventas quedan a nombre del cliente "Consumidor Final" (id 23).
[Route("api/cuentas-abiertas")]
[ApiController]
public partial class CuentasAbiertasController : ControllerBase
{
    private readonly FerreteriaContext _context;
    private readonly ColaSms _colaSms;
    private readonly IConfiguration _config;
    private readonly ILogger<CuentasAbiertasController> _logger;

    // Mismos límites que POST api/Ventas
    private const int MaxLineasPorCuenta = 200;
    private const int MaxCantidadPorLinea = 100_000;
    private const int MaxLargoEtiqueta = 80; // cuentas_abiertas.etiqueta es VARCHAR(80)

    public CuentasAbiertasController(FerreteriaContext context, ColaSms colaSms, IConfiguration config, ILogger<CuentasAbiertasController> logger)
    {
        _context = context;
        _colaSms = colaSms;
        _config = config;
        _logger = logger;
    }

    // =========================================================================
    // GET api/cuentas-abiertas  → cuentas con estado "abierta", con ítems y total
    // =========================================================================
    [HttpGet]
    public async Task<ActionResult<IEnumerable<CuentaAbiertaDto>>> GetCuentasAbiertas()
    {
        var cuentas = await ConsultaCuentas()
            .Where(c => c.Estado == CuentaAbierta.EstadoAbierta)
            .OrderBy(c => c.FechaApertura)
            .ThenBy(c => c.Id)
            .ToListAsync();

        return Ok(cuentas.Select(ADto));
    }

    // GET api/cuentas-abiertas/{id}  (abierta o cerrada)
    [HttpGet("{id:int}")]
    public async Task<ActionResult<CuentaAbiertaDto>> GetCuenta(int id)
    {
        var cuenta = await ConsultaCuentas().FirstOrDefaultAsync(c => c.Id == id);
        if (cuenta == null)
        {
            return NotFound(new { exito = false, mensaje = $"La cuenta {id} no existe." });
        }
        return ADto(cuenta);
    }

    // =========================================================================
    // POST api/cuentas-abiertas
    //   { "etiqueta": "Mesa 1 - Familia Gómez", "idUsuario": 5 }
    //   o { "numeroMesa": 1, "nombre": "Familia Gómez", "idUsuario": 5 }  → etiqueta "Mesa 1 - Familia Gómez"
    // El usuario sale del token (claim "sub"); idUsuario solo se usa si el token no lo trae.
    // No puede haber dos cuentas abiertas con la misma etiqueta ni con el mismo número de mesa.
    // =========================================================================
    [HttpPost]
    public async Task<ActionResult<CuentaAbiertaDto>> PostCuenta([FromBody] CuentaAbiertaCrearDto dto)
    {
        if (dto.NumeroMesa is <= 0)
        {
            return BadRequest(new { exito = false, mensaje = "El número de mesa debe ser mayor que 0." });
        }
        var etiqueta = ArmarEtiqueta(dto);
        if (etiqueta.Length == 0)
        {
            return BadRequest(new { exito = false, mensaje = "Indique la mesa o la etiqueta de la cuenta (ej. \"Mesa 1 - Familia Gómez\")." });
        }
        if (etiqueta.Length > MaxLargoEtiqueta)
        {
            return BadRequest(new { exito = false, mensaje = $"La etiqueta admite como máximo {MaxLargoEtiqueta} caracteres." });
        }

        // cuentas_abiertas.idusuario es NOT NULL y FK a usuarios: el usuario debe existir y estar activo.
        // Se prefiere el del token para que nadie abra cuentas a nombre de otro cajero.
        var idUsuarioSolicitud = IdUsuarioDelToken() ?? dto.IdUsuario;
        if (idUsuarioSolicitud is not int idUsuario)
        {
            return BadRequest(new { exito = false, mensaje = "No se pudo identificar al usuario que abre la cuenta. Vuelva a iniciar sesión." });
        }
        var usuarioActivo = await _context.Usuarios
            .AsNoTracking()
            .AnyAsync(u => u.IdUsuario == idUsuario && u.Estado != false);
        if (!usuarioActivo)
        {
            return BadRequest(new { exito = false, mensaje = $"El usuario {idUsuario} no existe o está inactivo." });
        }

        var mesa = NumeroDeMesa(etiqueta);

        try
        {
            // Bloqueo lógico: dos cajas creando "Mesa 1" a la vez no generan dos cuentas abiertas iguales
            var resultado = await RegistroAtomico.EjecutarAsync<ActionResult<CuentaAbiertaDto>>(_context, "cuentas_abiertas:crear", async () =>
            {
                // Las cuentas abiertas son pocas (una por mesa): se comparan en memoria
                var abiertas = await _context.CuentasAbiertas
                    .AsNoTracking()
                    .Where(c => c.Estado == CuentaAbierta.EstadoAbierta)
                    .Select(c => c.Etiqueta)
                    .ToListAsync();

                var repetida = abiertas.FirstOrDefault(e =>
                    string.Equals(e.Trim(), etiqueta, StringComparison.OrdinalIgnoreCase)
                    || (mesa.HasValue && NumeroDeMesa(e) == mesa));
                if (repetida != null)
                {
                    var motivo = mesa.HasValue && NumeroDeMesa(repetida) == mesa ? $"la mesa {mesa}" : $"la etiqueta \"{etiqueta}\"";
                    return Conflict(new { exito = false, mensaje = $"Ya hay una cuenta abierta para {motivo}: \"{repetida}\"." });
                }

                var cuenta = new CuentaAbierta
                {
                    Etiqueta = etiqueta,
                    Estado = CuentaAbierta.EstadoAbierta,
                    IdUsuario = idUsuario,
                    IdCliente = ClienteGenerico.IdPorDefecto,
                    FechaApertura = AhoraColombia()
                };
                _context.CuentasAbiertas.Add(cuenta);
                await _context.SaveChangesAsync();

                return CreatedAtAction(nameof(GetCuenta), new { id = cuenta.Id }, ADto(cuenta));
            });
            return resultado;
        }
        catch (DbUpdateException dbEx)
        {
            _logger.LogError(dbEx, "Error de base de datos al crear la cuenta abierta");
            return BadRequest(new { exito = false, mensaje = "Error de base de datos al crear la cuenta abierta." });
        }
    }

    // =========================================================================
    // POST api/cuentas-abiertas/{id}/items  { "idProducto": 4, "cantidad": 2 }
    // Si el producto ya está en la cuenta, suma la cantidad (uq_cuenta_producto).
    // =========================================================================
    [HttpPost("{id:int}/items")]
    public async Task<ActionResult<CuentaAbiertaDto>> AgregarItem(int id, [FromBody] AgregarItemCuentaDto dto)
    {
        if (dto.Cantidad <= 0 || dto.Cantidad > MaxCantidadPorLinea)
        {
            return BadRequest(new { exito = false, mensaje = $"La cantidad debe estar entre 1 y {MaxCantidadPorLinea}." });
        }

        return await ModificarCuentaAsync(id, async cuenta =>
        {
            var producto = await _context.Productos
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == dto.IdProducto);
            if (producto == null)
            {
                return NotFound(new { exito = false, mensaje = $"El producto con ID {dto.IdProducto} no existe." });
            }
            if (!producto.Activo)
            {
                return BadRequest(new { exito = false, mensaje = $"El producto {producto.Nombre} está inactivo y no se puede vender." });
            }

            var linea = cuenta.Detalles.FirstOrDefault(d => d.IdProducto == dto.IdProducto);
            var nuevaCantidad = (linea?.Cantidad ?? 0) + dto.Cantidad;

            if (nuevaCantidad > MaxCantidadPorLinea)
            {
                return BadRequest(new { exito = false, mensaje = $"La cantidad por producto no puede superar {MaxCantidadPorLinea}." });
            }
            if (producto.Stock < nuevaCantidad)
            {
                return BadRequest(new { exito = false, mensaje = $"Stock insuficiente para {producto.Nombre}. Stock actual: {producto.Stock}, en la cuenta quedarían: {nuevaCantidad}." });
            }

            if (linea != null)
            {
                linea.Cantidad = nuevaCantidad;
                linea.PrecioUnitario = producto.Precio;
            }
            else
            {
                if (cuenta.Detalles.Count >= MaxLineasPorCuenta)
                {
                    return BadRequest(new { exito = false, mensaje = $"Una cuenta admite como máximo {MaxLineasPorCuenta} productos distintos." });
                }
                cuenta.Detalles.Add(new DetalleCuentaAbierta
                {
                    IdCuenta = cuenta.Id,
                    IdProducto = producto.Id,
                    Cantidad = nuevaCantidad,
                    PrecioUnitario = producto.Precio
                });
            }
            return null;
        });
    }

    // =========================================================================
    // PUT api/cuentas-abiertas/{id}/items/{idProducto}
    //   { "delta": 1 } / { "delta": -1 }  → suma o resta unidades
    //   { "cantidad": 5 }                 → fija la cantidad
    // Si la cantidad resultante es 0 la línea se elimina.
    // =========================================================================
    [HttpPut("{id:int}/items/{idProducto:int}")]
    public async Task<ActionResult<CuentaAbiertaDto>> ActualizarItem(int id, int idProducto, [FromBody] ActualizarItemCuentaDto dto)
    {
        if (dto.Delta.HasValue == dto.Cantidad.HasValue)
        {
            return BadRequest(new { exito = false, mensaje = "Envíe \"delta\" (+1 / -1) o \"cantidad\", solo uno de los dos." });
        }
        if (dto.Cantidad.HasValue && (dto.Cantidad.Value < 0 || dto.Cantidad.Value > MaxCantidadPorLinea))
        {
            return BadRequest(new { exito = false, mensaje = $"La cantidad debe estar entre 0 y {MaxCantidadPorLinea}." });
        }
        if (dto.Delta.HasValue && (dto.Delta.Value == 0 || Math.Abs(dto.Delta.Value) > MaxCantidadPorLinea))
        {
            return BadRequest(new { exito = false, mensaje = "El delta no es válido." });
        }

        return await ModificarCuentaAsync(id, async cuenta =>
        {
            var linea = cuenta.Detalles.FirstOrDefault(d => d.IdProducto == idProducto);
            if (linea == null)
            {
                return NotFound(new { exito = false, mensaje = $"El producto {idProducto} no está en la cuenta." });
            }

            var nuevaCantidad = dto.Cantidad ?? linea.Cantidad + dto.Delta!.Value;
            if (nuevaCantidad <= 0)
            {
                cuenta.Detalles.Remove(linea);
                _context.DetalleCuentaAbierta.Remove(linea);
                return null;
            }
            if (nuevaCantidad > MaxCantidadPorLinea)
            {
                return BadRequest(new { exito = false, mensaje = $"La cantidad por producto no puede superar {MaxCantidadPorLinea}." });
            }

            // Solo al aumentar hace falta revisar el stock
            if (nuevaCantidad > linea.Cantidad)
            {
                var producto = await _context.Productos
                    .AsNoTracking()
                    .Where(p => p.Id == idProducto)
                    .Select(p => new { p.Nombre, p.Stock, p.Precio, p.Activo })
                    .FirstOrDefaultAsync();
                if (producto == null || !producto.Activo)
                {
                    return NotFound(new { exito = false, mensaje = $"El producto con ID {idProducto} ya no está disponible." });
                }
                if (producto.Stock < nuevaCantidad)
                {
                    return BadRequest(new { exito = false, mensaje = $"Stock insuficiente para {producto.Nombre}. Stock actual: {producto.Stock}, solicitado: {nuevaCantidad}." });
                }
                linea.PrecioUnitario = producto.Precio;
            }

            linea.Cantidad = nuevaCantidad;
            return null;
        });
    }

    // DELETE api/cuentas-abiertas/{id}/items/{idProducto}  → quita el producto de la cuenta
    [HttpDelete("{id:int}/items/{idProducto:int}")]
    public async Task<ActionResult<CuentaAbiertaDto>> QuitarItem(int id, int idProducto)
    {
        return await ModificarCuentaAsync(id, cuenta =>
        {
            var linea = cuenta.Detalles.FirstOrDefault(d => d.IdProducto == idProducto);
            if (linea == null)
            {
                return Task.FromResult<ActionResult?>(NotFound(new { exito = false, mensaje = $"El producto {idProducto} no está en la cuenta." }));
            }
            cuenta.Detalles.Remove(linea);
            _context.DetalleCuentaAbierta.Remove(linea);
            return Task.FromResult<ActionResult?>(null);
        });
    }

    // =========================================================================
    // POST api/cuentas-abiertas/{id}/cancelar  (sin cuerpo)
    // Para mesas abiertas por error: solo si NO tienen productos. Queda con estado "cancelada"
    // y fecha_cierre, sin venta (el registro se conserva). Responde la cuenta con su nuevo estado.
    // =========================================================================
    [HttpPost("{id:int}/cancelar")]
    public async Task<ActionResult<CuentaAbiertaDto>> CancelarCuenta(int id)
    {
        return await ModificarCuentaAsync(id, cuenta =>
        {
            if (cuenta.Detalles.Count > 0)
            {
                var unidades = cuenta.Detalles.Sum(d => d.Cantidad);
                return Task.FromResult<ActionResult?>(BadRequest(new
                {
                    exito = false,
                    mensaje = $"La mesa \"{cuenta.Etiqueta}\" tiene {unidades} producto(s). Quítelos antes de cancelarla o genere el pago."
                }));
            }
            cuenta.Estado = CuentaAbierta.EstadoCancelada;
            cuenta.FechaCierre = AhoraColombia();
            return Task.FromResult<ActionResult?>(null);
        });
    }

    // =========================================================================
    // POST api/cuentas-abiertas/{id}/generar-pago
    //   Cuerpo: { "metodoPago": "Efectivo", "claveIdempotencia": "<uuid>" }
    //   (la clave también puede llegar en la cabecera X-Idempotency-Key)
    // En UNA transacción: valida cuenta e idempotencia → bloquea y valida stock → crea venta y
    // detalleventa (cliente 23) → descuenta stock → cierra la cuenta con id_venta_generada → commit.
    // Un reenvío con la misma clave (fallo de red) devuelve la misma venta sin cobrar dos veces.
    // =========================================================================
    [HttpPost("{id:int}/generar-pago")]
    public async Task<ActionResult> GenerarPago(
        int id,
        [FromBody] GenerarPagoCuentaDto? dto,
        [FromHeader(Name = IdempotenciaVentas.Cabecera)] string? claveCabecera)
    {
        var metodoPago = NormalizarMetodoPago(dto?.MetodoPago);
        if (metodoPago == null)
        {
            return BadRequest(new { exito = false, mensaje = $"Método de pago no válido: '{dto?.MetodoPago}'. {MetodosPago.MensajeValidos}" });
        }

        var claveTexto = !string.IsNullOrWhiteSpace(dto?.ClaveIdempotencia) ? dto!.ClaveIdempotencia : claveCabecera;
        Guid? claveIdempotencia = null;
        if (!string.IsNullOrWhiteSpace(claveTexto))
        {
            if (!Guid.TryParse(claveTexto, out var claveParseada) || claveParseada == Guid.Empty)
            {
                return BadRequest(new { exito = false, mensaje = "La clave de idempotencia debe ser un UUID válido." });
            }
            claveIdempotencia = claveParseada;
        }

        // La huella identifica "qué se está cobrando": la misma clave para otra cuenta u otro método se rechaza
        var huella = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"cuenta:{id}|{metodoPago}")));

        var strategy = _context.Database.CreateExecutionStrategy();
        (int IdVenta, decimal Total, List<(string Nombre, int Stock)> StockBajo)? ventaConfirmada = null;

        Func<Task<ActionResult>> procesarPago = async () =>
        {
            _context.ChangeTracker.Clear();
            ventaConfirmada = null;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1a. Idempotencia: reserva la clave en la misma transacción (igual que POST api/Ventas)
                if (claveIdempotencia.HasValue)
                {
                    var ahora = DateTime.UtcNow;
                    var limite = ahora - IdempotenciaVentas.Vigencia;
                    var reservada = await _context.Database.ExecuteSqlInterpolatedAsync($@"
                        INSERT INTO idempotencia_ventas (clave, huella, creado_en)
                        VALUES ({claveIdempotencia.Value}, {huella}, {ahora})
                        ON CONFLICT (clave) DO UPDATE
                            SET huella = EXCLUDED.huella, creado_en = EXCLUDED.creado_en,
                                id_venta = NULL, codigo_estado = NULL, respuesta = NULL
                            WHERE idempotencia_ventas.creado_en < {limite}");

                    if (reservada == 0)
                    {
                        await RollbackSeguroAsync(transaction);
                        var previo = await BuscarClaveVigenteAsync(claveIdempotencia.Value);
                        return previo != null
                            ? RepetirRespuesta(previo, huella)
                            : Conflict(new { exito = false, mensaje = "Este pago se está procesando en otra petición. Espere un momento." });
                    }
                }

                // 1b. Cuenta existente y abierta (fila bloqueada hasta el commit)
                var cuenta = await BloquearCuentaAsync(id);
                if (cuenta == null)
                {
                    await RollbackSeguroAsync(transaction);
                    return NotFound(new { exito = false, mensaje = $"La cuenta {id} no existe." });
                }
                if (cuenta.Estado != CuentaAbierta.EstadoAbierta)
                {
                    await RollbackSeguroAsync(transaction);
                    var detalleVenta = cuenta.IdVentaGenerada.HasValue ? $" (venta #{cuenta.IdVentaGenerada})" : "";
                    return Conflict(new { exito = false, mensaje = $"La cuenta \"{cuenta.Etiqueta}\" ya fue cerrada{detalleVenta}." });
                }

                await _context.Entry(cuenta).Collection(c => c.Detalles).LoadAsync();
                if (cuenta.Detalles.Count == 0)
                {
                    await RollbackSeguroAsync(transaction);
                    return BadRequest(new { exito = false, mensaje = "La cuenta no tiene productos para cobrar." });
                }

                // 2. Stock: productos bloqueados en orden de id (evita deadlocks con otras cajas)
                var productoIds = cuenta.Detalles.Select(d => d.IdProducto).Distinct().OrderBy(x => x).ToArray();
                var productosDb = await _context.Productos
                    .FromSqlInterpolated($"SELECT * FROM productos WHERE id = ANY({productoIds}) ORDER BY id FOR UPDATE")
                    .ToListAsync();

                foreach (var linea in cuenta.Detalles)
                {
                    var producto = productosDb.FirstOrDefault(p => p.Id == linea.IdProducto);
                    if (producto == null || !producto.Activo)
                    {
                        await RollbackSeguroAsync(transaction);
                        return NotFound(new { exito = false, mensaje = $"El producto con ID {linea.IdProducto} ya no está disponible. Quítelo de la cuenta." });
                    }
                    if (producto.Stock < linea.Cantidad)
                    {
                        await RollbackSeguroAsync(transaction);
                        return BadRequest(new { exito = false, mensaje = $"Stock insuficiente para el producto {producto.Nombre}. Stock actual: {producto.Stock}, solicitado: {linea.Cantidad}" });
                    }
                }

                // 3 y 4. Venta definitiva + detalle, con precio vigente de la BD, y descuento de stock
                var stockInicial = productosDb.ToDictionary(p => p.Id, p => p.Stock);
                var venta = new Ventas
                {
                    Fecha = DateTime.UtcNow, // ventas.fecha se guarda en UTC (igual que POST api/Ventas)
                    // El cliente de la cuenta (siempre el por defecto, id 23, asignado al abrirla)
                    IdCliente = cuenta.IdCliente,
                    MetodoPago = metodoPago,
                    DetalleVenta = new List<DetalleVenta>()
                };

                foreach (var linea in cuenta.Detalles.OrderBy(d => d.IdDetalle))
                {
                    var producto = productosDb.First(p => p.Id == linea.IdProducto);
                    producto.Stock -= linea.Cantidad;
                    venta.ValorTotal += producto.Precio * linea.Cantidad;
                    venta.DetalleVenta.Add(new DetalleVenta
                    {
                        IdProducto = producto.Id,
                        Cantidad = linea.Cantidad,
                        PrecioUnitario = producto.Precio
                    });
                }

                _context.Ventas.Add(venta);
                await _context.SaveChangesAsync(); // asigna venta.Id

                // 5. Cierre de la cuenta
                cuenta.Estado = CuentaAbierta.EstadoCerrada;
                cuenta.FechaCierre = AhoraColombia();
                cuenta.IdVentaGenerada = venta.Id;
                await _context.SaveChangesAsync();

                // Datos reales del cliente para la factura (mismo formato que POST api/Ventas)
                var clienteResumen = await _context.Clientes
                    .AsNoTracking()
                    .Where(c => c.Id == cuenta.IdCliente)
                    .Select(c => new ClienteResumenDto { Id = c.Id, Nombre = c.Nombre, Cedula = c.Cedula })
                    .FirstOrDefaultAsync()
                    ?? new ClienteResumenDto { Id = cuenta.IdCliente, Nombre = ClienteGenerico.Nombre, Cedula = ClienteGenerico.Cedula };

                var ventaDto = new VentaDto
                {
                    Id = venta.Id,
                    Fecha = TimeZoneInfo.ConvertTimeFromUtc(venta.Fecha, ZonaColombia),
                    ValorTotal = venta.ValorTotal,
                    IdCliente = venta.IdCliente,
                    MetodoPago = venta.MetodoPago,
                    IdClienteNavigation = clienteResumen,
                    DetalleVenta = venta.DetalleVenta.Select(d =>
                    {
                        var producto = productosDb.First(p => p.Id == d.IdProducto);
                        return new DetalleVentaDto
                        {
                            IdDetalle = d.IdDetalle,
                            IdVenta = venta.Id,
                            IdProducto = d.IdProducto,
                            Cantidad = d.Cantidad,
                            PrecioUnitario = d.PrecioUnitario,
                            IdProductoNavigation = new ProductoResumenDto { Id = producto.Id, Nombre = producto.Nombre, Precio = producto.Precio }
                        };
                    }).ToList()
                };

                var cuerpo = new
                {
                    exito = true,
                    mensaje = $"Pago de la cuenta \"{cuenta.Etiqueta}\" generado con éxito.",
                    idCuenta = cuenta.Id,
                    etiqueta = cuenta.Etiqueta,
                    data = ventaDto,
                    productosActualizados = productosDb.Select(p => new { id = p.Id, stock = p.Stock }).ToList()
                };

                if (claveIdempotencia.HasValue)
                {
                    var json = JsonSerializer.Serialize(cuerpo, OpcionesJson);
                    await _context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE idempotencia_ventas SET id_venta = {venta.Id}, codigo_estado = {StatusCodes.Status201Created}, respuesta = {json} WHERE clave = {claveIdempotencia.Value}");
                }

                // 6. Confirmación
                await transaction.CommitAsync();

                var stockBajo = productosDb
                    .Where(p => p.Stock <= UmbralStockBajo && stockInicial[p.Id] > UmbralStockBajo)
                    .Select(p => (p.Nombre, p.Stock))
                    .ToList();
                ventaConfirmada = (venta.Id, venta.ValorTotal, stockBajo);

                return StatusCode(StatusCodes.Status201Created, cuerpo);
            }
            catch
            {
                await RollbackSeguroAsync(transaction);
                throw;
            }
        };

        try
        {
            ActionResult resultado;
            try
            {
                resultado = await strategy.ExecuteAsync(procesarPago);
            }
            catch (DbUpdateException dbEx) when (SecuenciasIds.EsLlavePrimariaDuplicada(dbEx))
            {
                // Secuencias de ids atrasadas: todo se revirtió; se sincronizan y se reintenta una vez
                await SecuenciasIds.SincronizarAsync(_context, "ventas");
                await SecuenciasIds.SincronizarAsync(_context, "detalleventa");
                resultado = await strategy.ExecuteAsync(procesarPago);
            }

            if (ventaConfirmada.HasValue)
            {
                AvisarStockBajo(ventaConfirmada.Value.IdVenta, ventaConfirmada.Value.StockBajo);
            }
            return resultado;
        }
        catch (DbUpdateException dbEx)
        {
            _logger.LogError(dbEx, "Error de base de datos al generar el pago de la cuenta {IdCuenta}", id);
            return BadRequest(new { exito = false, mensaje = "Error de base de datos al generar el pago." });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado al generar el pago de la cuenta {IdCuenta}", id);
            return StatusCode(500, new { exito = false, mensaje = "Ocurrió un error inesperado al generar el pago." });
        }
    }

    private const int UmbralStockBajo = 10;

    // SMS al administrador por productos que cruzaron el umbral (el Consumidor Final no tiene teléfono)
    private void AvisarStockBajo(int idVenta, List<(string Nombre, int Stock)> stockBajo)
    {
        try
        {
            var telefonoAdmin = _config["Sms:TelefonoAdmin"];
            if (stockBajo.Count == 0 || string.IsNullOrWhiteSpace(telefonoAdmin)) return;
            var lista = string.Join(", ", stockBajo.Select(p => $"{p.Nombre} ({p.Stock})"));
            var texto = $"La Micho: stock bajo tras la venta #{idVenta}: {lista}";
            _colaSms.Encolar(telefonoAdmin, texto.Length > 300 ? texto[..297] + "..." : texto, "alerta stock bajo");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo encolar la alerta de stock bajo de la venta #{IdVenta}", idVenta);
        }
    }

    private JsonSerializerOptions OpcionesJson =>
        HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;

    private Task<IdempotenciaVenta?> BuscarClaveVigenteAsync(Guid clave)
    {
        var limite = DateTime.UtcNow - IdempotenciaVentas.Vigencia;
        return _context.IdempotenciaVentas
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Clave == clave && i.CreadoEn >= limite && i.CodigoEstado != null);
    }

    private ActionResult RepetirRespuesta(IdempotenciaVenta registro, string huella)
    {
        if (registro.Huella != huella)
        {
            return UnprocessableEntity(new { exito = false, mensaje = "La clave de idempotencia ya se usó para otro pago. Genere una clave nueva." });
        }
        Response.Headers[IdempotenciaVentas.CabeceraRepeticion] = "true";
        return new ContentResult
        {
            StatusCode = registro.CodigoEstado,
            ContentType = "application/json; charset=utf-8",
            Content = registro.Respuesta
        };
    }

    // Reglas compartidas con el otro controlador de ventas (Services/MetodosPago.cs)
    private static string? NormalizarMetodoPago(string? metodoPago) => MetodosPago.Normalizar(metodoPago);

    // =========================================================================
    // AUXILIARES
    // =========================================================================

    // Ejecuta un cambio sobre las líneas de una cuenta ABIERTA dentro de una transacción, con la fila
    // de la cuenta bloqueada (FOR UPDATE): dos cajas tocando la misma mesa se atienden en orden y
    // nunca se pierde una suma ni se duplica la línea del mismo producto.
    // "cambio" devuelve un error (se revierte) o null (se guarda y se responde la cuenta actualizada).
    private async Task<ActionResult<CuentaAbiertaDto>> ModificarCuentaAsync(int idCuenta, Func<CuentaAbierta, Task<ActionResult?>> cambio)
    {
        try
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var cuenta = await BloquearCuentaAsync(idCuenta);
                    if (cuenta == null)
                    {
                        await RollbackSeguroAsync(transaction);
                        return (ActionResult<CuentaAbiertaDto>)NotFound(new { exito = false, mensaje = $"La cuenta {idCuenta} no existe." });
                    }
                    if (cuenta.Estado != CuentaAbierta.EstadoAbierta)
                    {
                        await RollbackSeguroAsync(transaction);
                        return Conflict(new { exito = false, mensaje = $"La cuenta \"{cuenta.Etiqueta}\" ya está cerrada." });
                    }

                    await _context.Entry(cuenta).Collection(c => c.Detalles).LoadAsync();

                    var error = await cambio(cuenta);
                    if (error != null)
                    {
                        await RollbackSeguroAsync(transaction);
                        return (ActionResult<CuentaAbiertaDto>)error;
                    }

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch
                {
                    await RollbackSeguroAsync(transaction);
                    throw;
                }

                // Respuesta con nombres de producto y total recalculado
                _context.ChangeTracker.Clear();
                var actualizada = await ConsultaCuentas().FirstAsync(c => c.Id == idCuenta);
                return (ActionResult<CuentaAbiertaDto>)Ok(ADto(actualizada));
            });
        }
        catch (DbUpdateException dbEx)
        {
            _logger.LogError(dbEx, "Error de base de datos al modificar la cuenta abierta {IdCuenta}", idCuenta);
            return BadRequest(new { exito = false, mensaje = "Error de base de datos al modificar la cuenta." });
        }
    }

    // Lee la cuenta bloqueando su fila hasta el final de la transacción
    // (ToListAsync en vez de FirstOrDefaultAsync: EF no envuelve el SQL en una subconsulta con LIMIT)
    private async Task<CuentaAbierta?> BloquearCuentaAsync(int idCuenta) =>
        (await _context.CuentasAbiertas
            .FromSqlInterpolated($"SELECT * FROM cuentas_abiertas WHERE id = {idCuenta} FOR UPDATE")
            .ToListAsync())
        .FirstOrDefault();

    private IQueryable<CuentaAbierta> ConsultaCuentas() =>
        _context.CuentasAbiertas
            .AsNoTracking()
            .Include(c => c.Detalles)
                .ThenInclude(d => d.IdProductoNavigation);

    private static CuentaAbiertaDto ADto(CuentaAbierta c)
    {
        // Se muestra el precio vigente del producto (es el que se cobrará al generar el pago)
        var items = c.Detalles
            .OrderBy(d => d.IdDetalle)
            .Select(d =>
            {
                var precio = d.IdProductoNavigation?.Precio ?? d.PrecioUnitario;
                return new ItemCuentaDto
                {
                    IdDetalle = d.IdDetalle,
                    IdProducto = d.IdProducto,
                    Nombre = d.IdProductoNavigation?.Nombre ?? $"Producto {d.IdProducto}",
                    PrecioUnitario = precio,
                    Cantidad = d.Cantidad,
                    Subtotal = precio * d.Cantidad,
                    StockDisponible = d.IdProductoNavigation?.Stock
                };
            })
            .ToList();

        return new CuentaAbiertaDto
        {
            Id = c.Id,
            Etiqueta = c.Etiqueta,
            Estado = c.Estado,
            IdUsuario = c.IdUsuario,
            IdCliente = c.IdCliente,
            FechaApertura = c.FechaApertura,
            FechaCierre = c.FechaCierre,
            IdVentaGenerada = c.IdVentaGenerada,
            Items = items,
            Total = items.Sum(i => i.Subtotal)
        };
    }

    // "Mesa 3" + "Familia Gómez" → "Mesa 3 - Familia Gómez". Si llega "etiqueta" se usa tal cual.
    private static string ArmarEtiqueta(CuentaAbiertaCrearDto dto)
    {
        var etiqueta = Regex.Replace((dto.Etiqueta ?? string.Empty).Trim(), @"\s+", " ");
        if (etiqueta.Length > 0 || !dto.NumeroMesa.HasValue) return etiqueta;
        var nombre = Regex.Replace((dto.Nombre ?? string.Empty).Trim(), @"\s+", " ");
        return nombre.Length > 0 ? $"Mesa {dto.NumeroMesa} - {nombre}" : $"Mesa {dto.NumeroMesa}";
    }

    // Número de mesa de una etiqueta que empieza por "Mesa N" ("Mesa 1", "mesa 1 - Gómez", "Mesa #1").
    // Etiquetas libres ("Domicilio Juan", "Barra") devuelven null y solo se comparan completas.
    private static int? NumeroDeMesa(string etiqueta)
    {
        var m = Regex.Match(etiqueta, @"^\s*mesa\s*#?\s*([0-9]{1,6})(?![0-9])", RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    private int? IdUsuarioDelToken() =>
        int.TryParse(User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var idUsuario) ? idUsuario : null;

    // Columnas "timestamp without time zone": hora local de Colombia con Kind=Unspecified
    // (Npgsql rechaza DateTime con Kind=Utc en columnas sin zona horaria).
    private static readonly TimeZoneInfo ZonaColombia = ObtenerZonaColombia();

    private static TimeZoneInfo ObtenerZonaColombia()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
        }
        catch (Exception)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Colombia", TimeSpan.FromHours(-5), "Colombia", "Colombia");
        }
    }

    private static DateTime AhoraColombia() =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, ZonaColombia), DateTimeKind.Unspecified);

    private static async Task RollbackSeguroAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Rollback no ejecutado (conexión ya cerrada): {ex.Message}");
        }
    }
}

// ============================ DTOs ============================
public class CuentaAbiertaCrearDto
{
    public string? Etiqueta { get; set; }
    // Alternativa a Etiqueta: se arma "Mesa {NumeroMesa} - {Nombre}"
    public int? NumeroMesa { get; set; }
    public string? Nombre { get; set; }
    public int? IdUsuario { get; set; }
}

public class AgregarItemCuentaDto
{
    public int IdProducto { get; set; }
    public int Cantidad { get; set; } = 1;
}

public class ActualizarItemCuentaDto
{
    public int? Delta { get; set; }
    public int? Cantidad { get; set; }
}

public class GenerarPagoCuentaDto
{
    public string? MetodoPago { get; set; }
    public string? ClaveIdempotencia { get; set; }
}

public class ItemCuentaDto
{
    public int IdDetalle { get; init; }
    public int IdProducto { get; init; }
    public string Nombre { get; init; } = null!;
    public decimal PrecioUnitario { get; init; }
    public int Cantidad { get; init; }
    public decimal Subtotal { get; init; }
    public int? StockDisponible { get; init; }
}

public class CuentaAbiertaDto
{
    public int Id { get; init; }
    public string Etiqueta { get; init; } = null!;
    public string Estado { get; init; } = null!;
    public int? IdUsuario { get; init; }
    public int? IdCliente { get; init; }
    public DateTime FechaApertura { get; init; }
    public DateTime? FechaCierre { get; init; }
    public int? IdVentaGenerada { get; init; }
    public List<ItemCuentaDto> Items { get; init; } = new();
    public decimal Total { get; init; }
}
