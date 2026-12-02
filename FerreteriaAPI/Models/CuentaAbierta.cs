using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FerreteriaAPI.Models;

// Cuenta abierta del POS (ej. "Mesa 1"): agrupa productos que el cliente va pidiendo y se cobra
// después con "Generar Pago". Mientras está abierta NO descuenta stock; el descuento definitivo
// ocurre al cerrarla, cuando se crea la venta real en ventas/detalleventa.
[Table("cuentas_abiertas")]
public class CuentaAbierta
{
    public const string EstadoAbierta = "abierta";
    public const string EstadoCerrada = "cerrada";
    public const string EstadoCancelada = "cancelada";

    [Key]
    [Column("id")]
    public int Id { get; set; }

    // VARCHAR(80) NOT NULL
    [Column("etiqueta")]
    [MaxLength(80)]
    public string Etiqueta { get; set; } = null!;

    // VARCHAR(20) NOT NULL, CHECK IN ('abierta','cerrada','cancelada')
    [Column("estado")]
    [MaxLength(20)]
    public string Estado { get; set; } = EstadoAbierta;

    // NOT NULL, FK -> usuarios.idusuario
    [Column("idusuario")]
    public int IdUsuario { get; set; }

    // NOT NULL, FK -> clientes.id (siempre el cliente por defecto, id 23)
    [Column("idcliente")]
    public int IdCliente { get; set; }

    // timestamp without time zone: se guarda la hora local de Colombia (DateTimeKind.Unspecified)
    [Column("fecha_apertura")]
    public DateTime FechaApertura { get; set; }

    [Column("fecha_cierre")]
    public DateTime? FechaCierre { get; set; }

    [Column("id_venta_generada")]
    public int? IdVentaGenerada { get; set; }

    public virtual ICollection<DetalleCuentaAbierta> Detalles { get; set; } = new List<DetalleCuentaAbierta>();

    public virtual Ventas? IdVentaGeneradaNavigation { get; set; }

    public virtual Usuarios? IdUsuarioNavigation { get; set; }

    public virtual Clientes? IdClienteNavigation { get; set; }
}

// Línea de una cuenta abierta. (id_cuenta, idproducto) es único (uq_cuenta_producto): agregar un
// producto que ya está en la cuenta suma la cantidad en lugar de crear otra fila.
[Table("detalle_cuenta_abierta")]
public class DetalleCuentaAbierta
{
    [Key]
    [Column("iddetalle")]
    public int IdDetalle { get; set; }

    [Column("id_cuenta")]
    public int IdCuenta { get; set; }

    [Column("idproducto")]
    public int IdProducto { get; set; }

    [Column("cantidad")]
    public int Cantidad { get; set; }

    // Precio del producto al momento de agregarlo (referencia). Al generar el pago se cobra
    // siempre el precio vigente en productos, igual que POST api/Ventas.
    [Column("preciounitario")]
    public decimal PrecioUnitario { get; set; }

    public virtual CuentaAbierta? IdCuentaNavigation { get; set; }

    public virtual Producto? IdProductoNavigation { get; set; }
}
