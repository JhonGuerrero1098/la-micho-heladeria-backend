using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using FerreteriaAPI.Models;

namespace FerreteriaAPI.Models;

public partial class FerreteriaContext : DbContext
{
    public FerreteriaContext()
    {
    }

    public FerreteriaContext(DbContextOptions<FerreteriaContext> options)
        : base(options)
    {
    }

    public virtual DbSet<Categorias> Categoria { get; set; }
    public virtual DbSet<Clientes> Clientes { get; set; }
    public virtual DbSet<DetalleVenta> DetalleVenta { get; set; }
    public virtual DbSet<Producto> Productos { get; set; }
    public virtual DbSet<Proveedor> Proveedores { get; set; }
    public virtual DbSet<Roles> Roles { get; set; }
    public virtual DbSet<Usuarios> Usuarios { get; set; }
    public virtual DbSet<Ventas> Ventas { get; set; }
    public virtual DbSet<CuentaAbierta> CuentasAbiertas { get; set; }
    public virtual DbSet<DetalleCuentaAbierta> DetalleCuentaAbierta { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Mapeo estricto de nombres de tablas en minúsculas para PostgreSQL (Supabase)

        modelBuilder.Entity<Categorias>(entity =>
        {
            entity.ToTable("categoria"); // <-- Forzamos minúscula
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.NombreCategoria).HasColumnName("nombrecategoria").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Descripcion).HasColumnName("descripcion").HasMaxLength(255).IsUnicode(false);
        });

        // [CLIENTES DESHABILITADO] Este mapeo NO se comenta a propósito: ventas.idcliente es llave foránea
        // a clientes y el cliente genérico "Consumidor Final" (Services/ClienteGenerico.cs) vive en esta tabla.
        // Comentarlo rompería IdClienteNavigation en Ventas y la creación/validación del cliente por defecto.
        modelBuilder.Entity<Clientes>(entity =>
        {
            entity.ToTable("clientes"); // <-- Forzamos minúscula
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Cedula).HasColumnName("cedula").HasMaxLength(20).IsUnicode(false);
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Nombre).HasColumnName("nombre").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Telefono).HasColumnName("telefono").HasMaxLength(20).IsUnicode(false);
        });

        modelBuilder.Entity<DetalleVenta>(entity =>
        {
            entity.ToTable("detalleventa"); // <-- Forzamos minúscula
            entity.HasKey(e => e.IdDetalle);

            entity.Property(e => e.IdDetalle).HasColumnName("iddetalle");
            entity.Property(e => e.IdVenta).HasColumnName("idventa");
            entity.Property(e => e.IdProducto).HasColumnName("idproducto");
            entity.Property(e => e.Cantidad).HasColumnName("cantidad");
            entity.Property(e => e.PrecioUnitario).HasColumnName("preciounitario").HasColumnType("decimal(18, 2)");

            entity.HasOne(d => d.IdProductoNavigation).WithMany(p => p.DetalleVenta)
                .HasForeignKey(d => d.IdProducto)
                .OnDelete(DeleteBehavior.ClientSetNull);

            entity.HasOne(d => d.IdVentaNavigation).WithMany(p => p.DetalleVenta)
                .HasForeignKey(d => d.IdVenta);
        });

        modelBuilder.Entity<Producto>(entity =>
        {
            entity.ToTable("productos"); // <-- Forzamos minúscula
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Nombre).HasColumnName("nombre").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Precio).HasColumnName("precio").HasColumnType("decimal(18, 2)");
            entity.Property(e => e.Stock).HasColumnName("stock");
            entity.Property(e => e.Descripcion).HasColumnName("descripcion").HasMaxLength(250).IsUnicode(false);
            entity.Property(e => e.IdCategoria).HasColumnName("idcategoria");
            entity.Property(e => e.IdProveedor).HasColumnName("idproveedor");
            entity.Property(e => e.CodigoBarras).HasColumnName("codigobarras").HasMaxLength(50).IsUnicode(false);
            entity.Property(e => e.Activo).HasColumnName("activo");

            entity.HasOne(d => d.IdCategoriaNavigation).WithMany(p => p.Productos)
                .HasForeignKey(d => d.IdCategoria);

            entity.HasOne(d => d.IdProveedorNavigation).WithMany(p => p.Productos)
                .HasForeignKey(d => d.IdProveedor);
        });

        modelBuilder.Entity<Proveedor>(entity =>
        {
            entity.ToTable("proveedores"); // <-- Forzamos minúscula
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.NombreProveedor).HasColumnName("nombreproveedor").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.NombreContacto).HasColumnName("nombrecontacto").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Telefono).HasColumnName("telefono").HasMaxLength(50).IsUnicode(false);
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Direccion).HasColumnName("direccion").HasMaxLength(150).IsUnicode(false);
        });

        modelBuilder.Entity<Roles>(entity =>
        {
            entity.ToTable("roles"); // <-- Forzamos minúscula
            entity.HasKey(e => e.IdRol);

            entity.Property(e => e.IdRol).HasColumnName("idrol");
            entity.Property(e => e.NombreRol).HasColumnName("nombrerol").HasMaxLength(150).IsUnicode(false);
            entity.Property(e => e.Descripcion).HasColumnName("descripcion").HasMaxLength(150).IsUnicode(false);
        });

        modelBuilder.Entity<Usuarios>(entity =>
        {
            entity.ToTable("usuarios"); // <-- Forzamos minúscula
            entity.HasKey(e => e.IdUsuario);

            entity.Property(e => e.IdUsuario).HasColumnName("idusuario");
            entity.Property(e => e.NombreCompleto).HasColumnName("nombrecompleto").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(100).IsUnicode(false);
            entity.Property(e => e.ContrasenaHash).HasColumnName("contrasenahash").HasMaxLength(250).IsUnicode(false);
            entity.Property(e => e.IdRol).HasColumnName("idrol");
            entity.Property(e => e.Estado).HasColumnName("estado");
            entity.Property(e => e.FechaRegistro).HasColumnName("fecharegistro");

            entity.HasOne(d => d.IdRolNavigation).WithMany(p => p.Usuarios)
                .HasForeignKey(d => d.IdRol)
                .OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<Ventas>(entity =>
        {
            entity.ToTable("ventas"); // <-- Forzamos minúscula
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Fecha).HasColumnName("fecha");
            entity.Property(e => e.ValorTotal).HasColumnName("valortotal").HasColumnType("decimal(18, 2)");
            entity.Property(e => e.IdCliente).HasColumnName("idcliente");
            entity.Property(e => e.MetodoPago).HasColumnName("metodopago");

            entity.HasOne(d => d.IdClienteNavigation).WithMany(p => p.Venta)
                .HasForeignKey(d => d.IdCliente)
                .OnDelete(DeleteBehavior.ClientSetNull);
        });

        // Cuentas abiertas del POS (Database/cuentas_abiertas.sql)
        modelBuilder.Entity<CuentaAbierta>(entity =>
        {
            entity.ToTable("cuentas_abiertas");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Etiqueta).HasColumnName("etiqueta").HasMaxLength(80).IsRequired();
            entity.Property(e => e.Estado).HasColumnName("estado").HasMaxLength(20).IsRequired();
            entity.Property(e => e.IdUsuario).HasColumnName("idusuario");
            entity.Property(e => e.IdCliente).HasColumnName("idcliente");
            entity.Property(e => e.FechaApertura).HasColumnName("fecha_apertura").HasColumnType("timestamp without time zone");
            entity.Property(e => e.FechaCierre).HasColumnName("fecha_cierre").HasColumnType("timestamp without time zone");
            entity.Property(e => e.IdVentaGenerada).HasColumnName("id_venta_generada");

            // Borrar una cuenta borra sus líneas
            entity.HasMany(e => e.Detalles).WithOne(d => d.IdCuentaNavigation)
                .HasForeignKey(d => d.IdCuenta)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.IdVentaGeneradaNavigation).WithMany()
                .HasForeignKey(e => e.IdVentaGenerada)
                .OnDelete(DeleteBehavior.ClientSetNull);

            // idusuario -> usuarios.idusuario (NOT NULL)
            entity.HasOne(e => e.IdUsuarioNavigation).WithMany()
                .HasForeignKey(e => e.IdUsuario)
                .OnDelete(DeleteBehavior.Restrict);

            // idcliente -> clientes.id (NOT NULL). Sin colección inversa en Clientes para no tocar su mapeo.
            entity.HasOne(e => e.IdClienteNavigation).WithMany()
                .HasForeignKey(e => e.IdCliente)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DetalleCuentaAbierta>(entity =>
        {
            entity.ToTable("detalle_cuenta_abierta");
            entity.HasKey(e => e.IdDetalle);
            entity.HasIndex(e => new { e.IdCuenta, e.IdProducto }, "uq_cuenta_producto").IsUnique();

            entity.Property(e => e.IdDetalle).HasColumnName("iddetalle");
            entity.Property(e => e.IdCuenta).HasColumnName("id_cuenta");
            entity.Property(e => e.IdProducto).HasColumnName("idproducto");
            entity.Property(e => e.Cantidad).HasColumnName("cantidad");
            entity.Property(e => e.PrecioUnitario).HasColumnName("preciounitario").HasColumnType("numeric(12, 2)");

            entity.HasOne(d => d.IdProductoNavigation).WithMany()
                .HasForeignKey(d => d.IdProducto)
                .OnDelete(DeleteBehavior.ClientSetNull);
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}