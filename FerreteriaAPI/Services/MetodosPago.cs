using System.Globalization;
using System.Text;

namespace FerreteriaAPI.Services;

// Métodos de pago de La Micho Heladería. En ventas.metodopago solo se guardan estos tres valores,
// que son los que agrupa el reporte de ventas del día del frontend (Efectivo / Transferencia / Datáfono).
// Lo usan POST api/Ventas y POST api/cuentas-abiertas/{id}/generar-pago para que nunca difieran.
public static class MetodosPago
{
    public const string Efectivo = "Efectivo";
    public const string Transferencia = "Transferencia";
    public const string Datafono = "Datáfono";

    public const string MensajeValidos = "Use Efectivo, Transferencia (Nequi, Daviplata, billetera) o Datáfono (tarjeta).";

    // Devuelve el valor canónico, o null si no se reconoce. Sin método se asume Efectivo.
    // Quita tildes y compara por prefijo para tolerar texto mal codificado (ej. "DatÃ¡fono").
    public static string? Normalizar(string? metodoPago)
    {
        if (string.IsNullOrWhiteSpace(metodoPago)) return Efectivo;

        var valor = new string(metodoPago.Trim().ToLowerInvariant()
            .Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .ToArray());

        if (valor.StartsWith("efect") || valor == "contado") return Efectivo;

        if (valor.StartsWith("transf") || valor.StartsWith("billetera") || valor.StartsWith("nequi")
            || valor.StartsWith("daviplata") || valor.StartsWith("bre-b") || valor.StartsWith("breb"))
            return Transferencia;

        if (valor.StartsWith("dat") || valor.StartsWith("tarjeta") || valor.StartsWith("debito")
            || valor.StartsWith("credito"))
            return Datafono;

        return null;
    }
}
