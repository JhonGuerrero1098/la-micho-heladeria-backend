using FerreteriaAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace FerreteriaAPI.Services;

// Cliente por defecto de La Micho Heladería. Con el módulo de clientes deshabilitado, toda venta o
// cuenta abierta que llegue sin IdCliente se registra a nombre de este cliente, así ventas.idcliente
// siempre apunta a un registro válido de la tabla clientes (la llave foránea sigue intacta).
//
// El id se fija en 23 ("Consumidor Final - La Micho Heladería", ya creado en Supabase) y se puede
// cambiar sin recompilar con la configuración "ClienteGenerico:IdPorDefecto" (en Render: variable de
// entorno ClienteGenerico__IdPorDefecto). La API NO crea ni modifica este registro: solo lo verifica.
public static class ClienteGenerico
{
    // Valor por defecto si no hay configuración
    public const int IdPredeterminado = 23;

    // Solo se usan como texto de respaldo en respuestas si no se pudo leer el registro real
    public const string Cedula = "222222222222";
    public const string Nombre = "Consumidor Final - La Micho Heladería";

    // Id del cliente "Consumidor Final". Lo usan POST api/Ventas, las cuentas abiertas y las ventas
    // generadas desde ellas (CuentasAbiertasController).
    public static int IdPorDefecto { get; private set; } = IdPredeterminado;

    // Se llama en Program.cs antes de construir la app
    public static void Configurar(IConfiguration configuracion)
    {
        var id = configuracion.GetValue<int?>("ClienteGenerico:IdPorDefecto");
        if (id is > 0) IdPorDefecto = id.Value;
    }

    // Se llama al arrancar la API: solo comprueba que el cliente exista (no lo crea)
    public static async Task VerificarAsync(IServiceProvider servicios, ILogger logger)
    {
        try
        {
            using var scope = servicios.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<FerreteriaContext>();
            var nombre = await context.Clientes
                .AsNoTracking()
                .Where(c => c.Id == IdPorDefecto)
                .Select(c => c.Nombre)
                .FirstOrDefaultAsync();

            if (nombre == null)
                logger.LogError("El cliente por defecto con id {Id} NO existe en la tabla clientes; las ventas sin cliente fallarán por llave foránea", IdPorDefecto);
            else
                logger.LogInformation("Cliente por defecto: id {Id} '{Nombre}'", IdPorDefecto, nombre);
        }
        catch (Exception ex)
        {
            // No se detiene la API por esto
            logger.LogError(ex, "No se pudo verificar el cliente por defecto");
        }
    }
}
