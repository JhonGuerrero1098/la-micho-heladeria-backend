-- Cliente genérico / por defecto de La Micho Heladería (PostgreSQL / Supabase).
-- La API lo crea sola al arrancar (Services/ClienteGenerico.cs); este script es la alternativa
-- manual desde el editor SQL de Supabase. Es idempotente: no duplica el registro si ya existe.
INSERT INTO clientes (nombre, telefono, email, cedula)
SELECT 'Consumidor Final - La Micho Heladería', NULL, NULL, '222222222222'
WHERE NOT EXISTS (SELECT 1 FROM clientes WHERE cedula = '222222222222');

-- Opcional: asignar al cliente genérico las ventas antiguas que quedaron sin cliente
-- UPDATE ventas SET idcliente = (SELECT id FROM clientes WHERE cedula = '222222222222' ORDER BY id LIMIT 1)
-- WHERE idcliente IS NULL;
