using Npgsql;

namespace FerreteriaAPI.Services;

// Ajustes de la cadena de conexión a Supabase pensados para Render (servidor lejos de la base):
// solo se completan los parámetros que la cadena NO trae, así la configuración de Render
// (ConnectionStrings__DefaultConnection) siempre tiene la última palabra.
public static class ConexionBd
{
    public static string Ajustar(string? cadena)
    {
        if (string.IsNullOrWhiteSpace(cadena))
            throw new InvalidOperationException("Falta ConnectionStrings:DefaultConnection.");

        var b = new NpgsqlConnectionStringBuilder(cadena);

        // Pool del lado de la API: una conexión siempre lista evita el saludo TLS (~100–300 ms)
        // en la primera petición tras un rato sin uso.
        if (!Contiene(cadena, "Minimum Pool Size", "Min Pool Size", "MinPoolSize")) b.MinPoolSize = 1;

        // Supabase limita las conexiones (conexión directa ~60 en el plan gratuito). Una sola instancia
        // de Render no necesita más de 20; el valor por defecto de Npgsql (100) podría agotar el límite.
        if (!Contiene(cadena, "Maximum Pool Size", "Max Pool Size", "MaxPoolSize")) b.MaxPoolSize = 20;

        // Detecta a tiempo conexiones cortadas por la red/NAT en lugar de esperar al timeout del comando
        if (!Contiene(cadena, "Keepalive")) b.KeepAlive = 30;

        // Si Supabase no responde, fallar en 15 s (EnableRetryOnFailure reintenta) y no colgar la caja
        if (!Contiene(cadena, "Timeout")) b.Timeout = 15;

        // Pooler de Supabase en modo transacción (puerto 6543): no admite sentencias preparadas
        // persistentes; se dejan desactivadas explícitamente.
        if (b.Port == 6543 && !Contiene(cadena, "Max Auto Prepare", "MaxAutoPrepare")) b.MaxAutoPrepare = 0;

        return b.ConnectionString;
    }

    // Descripción sin contraseña para los logs
    public static string Describir(string cadena)
    {
        var b = new NpgsqlConnectionStringBuilder(cadena);
        var modo = b.Host?.Contains("pooler.supabase.com", StringComparison.OrdinalIgnoreCase) == true
            ? (b.Port == 6543 ? "pooler Supavisor (transacción)" : "pooler Supavisor (sesión)")
            : "conexión directa";
        return $"{b.Host}:{b.Port} [{modo}] pool {b.MinPoolSize}-{b.MaxPoolSize}, keepalive {b.KeepAlive}s, timeout {b.Timeout}s";
    }

    // ¿La cadena trae exactamente esa clave? ("Timeout" no coincide con "Command Timeout")
    private static bool Contiene(string cadena, params string[] claves) =>
        cadena.Split(';')
            .Select(par => par.Split('=', 2)[0].Trim())
            .Any(clave => claves.Any(c => string.Equals(clave, c, StringComparison.OrdinalIgnoreCase)));
}
