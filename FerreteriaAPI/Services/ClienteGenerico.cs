using FerreteriaAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace FerreteriaAPI.Services;

// Cliente por defecto de La Micho Heladería. Con el módulo de clientes deshabilitado, toda venta que
// llegue sin IdCliente se registra a nombre de este cliente, así ventas.idcliente siempre apunta a un
// registro válido de la tabla clientes (la llave foránea sigue intacta).
// La cédula 222222222222 es la que se usa en Colombia para "Consumidor Final".
public static class ClienteGenerico
{
    public const string Cedula = "222222222222";
    public const string Nombre = "Consumidor Final - La Micho Heladería";

    // Id fijo del cliente "Consumidor Final" en Supabase. Lo usan las cuentas abiertas y las ventas
    // generadas desde ellas (CuentasAbiertasController).
    public const int IdPorDefecto = 23;

    // Id ya resuelto (se consulta una sola vez por proceso)
    private static int? _idCache;

    // Se llama al arrancar la API: crea el cliente genérico si aún no existe en la base de datos
    public static async Task AsegurarAsync(IServiceProvider servicios, ILogger logger)
    {
        try
        {
            using var scope = servicios.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<FerreteriaContext>();
            var id = await ObtenerIdAsync(context);
            logger.LogInformation("Cliente genérico '{Nombre}' disponible con id {Id}", Nombre, id);
        }
        catch (Exception ex)
        {
            // No se detiene la API: PostVenta vuelve a intentarlo en la primera venta sin cliente
            logger.LogError(ex, "No se pudo crear/verificar el cliente genérico");
        }
    }

    // Devuelve el id del cliente genérico, creándolo si no existe
    public static async Task<int> ObtenerIdAsync(FerreteriaContext context)
    {
        if (_idCache.HasValue) return _idCache.Value;

        var id = await BuscarIdAsync(context);
        if (id == null)
        {
            var nuevo = new Clientes { Nombre = Nombre, Cedula = Cedula, Telefono = null, Email = null };
            context.Clientes.Add(nuevo);
            try
            {
                await context.SaveChangesAsync();
                id = nuevo.Id;
            }
            catch (DbUpdateException dbEx) when (SecuenciasIds.EsLlavePrimariaDuplicada(dbEx))
            {
                // Secuencia de ids atrasada: se corrige y se reintenta una vez
                context.Entry(nuevo).State = EntityState.Detached;
                await SecuenciasIds.SincronizarAsync(context, "clientes");
                nuevo = new Clientes { Nombre = Nombre, Cedula = Cedula };
                context.Clientes.Add(nuevo);
                await context.SaveChangesAsync();
                id = nuevo.Id;
            }
            catch (DbUpdateException)
            {
                // Otro proceso lo creó al mismo tiempo (cédula única): se usa ese registro
                context.ChangeTracker.Clear();
                id = await BuscarIdAsync(context) ?? throw new InvalidOperationException("No se pudo crear el cliente genérico.");
            }
        }

        _idCache = id;
        return id.Value;
    }

    private static Task<int?> BuscarIdAsync(FerreteriaContext context) =>
        context.Clientes
            .AsNoTracking()
            .Where(c => c.Cedula == Cedula)
            .OrderBy(c => c.Id)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync();
}
