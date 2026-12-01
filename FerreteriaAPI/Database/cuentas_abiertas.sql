-- Cuentas abiertas del POS (PostgreSQL / Supabase). Referencia del esquema que mapea
-- Models/CuentaAbierta.cs. Es idempotente (IF NOT EXISTS): si las tablas ya existen no cambia nada.
-- La API NO lo ejecuta sola; correrlo a mano en el editor SQL de Supabase solo si faltan las tablas.
CREATE TABLE IF NOT EXISTS cuentas_abiertas (
    id                 serial         PRIMARY KEY,
    etiqueta           varchar(100)   NOT NULL,
    estado             varchar(20)    NOT NULL DEFAULT 'abierta',
    idusuario          int4           NULL REFERENCES usuarios(idusuario),
    idcliente          int4           NULL REFERENCES clientes(id),
    fecha_apertura     timestamp without time zone NOT NULL DEFAULT now(),
    fecha_cierre       timestamp without time zone NULL,
    id_venta_generada  int4           NULL REFERENCES ventas(id)
);

CREATE TABLE IF NOT EXISTS detalle_cuenta_abierta (
    iddetalle       serial         PRIMARY KEY,
    id_cuenta       int4           NOT NULL REFERENCES cuentas_abiertas(id) ON DELETE CASCADE,
    idproducto      int4           NOT NULL REFERENCES productos(id),
    cantidad        int4           NOT NULL CHECK (cantidad > 0),
    preciounitario  numeric(12,2)  NOT NULL,
    CONSTRAINT uq_cuenta_producto UNIQUE (id_cuenta, idproducto)
);

CREATE INDEX IF NOT EXISTS ix_cuentas_abiertas_estado ON cuentas_abiertas (estado);
