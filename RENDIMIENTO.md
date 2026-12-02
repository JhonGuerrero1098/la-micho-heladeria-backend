# Rendimiento: Render + Supabase (La Micho Heladería)

## Qué hace ya la API
- **Pool de conexiones** (`Services/ConexionBd.cs`): si la cadena no los trae, fija `Minimum Pool Size=1` (una conexión siempre lista), `Max Pool Size=20`, `Keepalive=30` y `Timeout=15`. Con el pooler en modo transacción (puerto 6543) desactiva las sentencias preparadas. Lo que venga en la cadena de Render siempre tiene prioridad.
- **Arranque rápido:** la creación/verificación de `idempotencia_ventas` y del cliente 23 corre en segundo plano después de abrir el puerto (antes retrasaba cada arranque en frío).
- **Lecturas sin rastreo:** todos los GET usan `AsNoTracking()` o proyecciones `Select` (no cargan entidades completas).
- **Salud:**
  - `GET /api/health` y `GET /salud`: responden sin tocar la base. Úselos como *health check* y para despertar el servicio.
  - `GET /api/health/db`: `SELECT 1` medido (`baseDeDatosMs`). Solo para diagnóstico manual; no como health check.
- **Reintentos:** `EnableRetryOnFailure` (5 intentos); las transacciones manuales usan la estrategia de ejecución.

## Render
1. **Health Check Path:** `/api/health` (Settings → Health & Alerts).
2. **Plan gratuito = se duerme a los 15 min sin tráfico** y el primer request tarda 30–60 s. Opciones: plan Starter (siempre encendido) o un monitor externo (UptimeRobot, cron-job.org) que llame `GET /api/health` cada 10 min en horario de atención. El login ya llama `/salud` al abrirse para despertar al servidor mientras se escriben las credenciales.
3. **Región:** el servicio de Render debe estar en la misma región (o la más cercana) que el proyecto de Supabase. Cada consulta paga la ida y vuelta entre regiones.
4. **Variables de entorno:** `ConnectionStrings__DefaultConnection` (ver abajo), `Jwt__Clave`, `Sms__*`, opcional `ClienteGenerico__IdPorDefecto` (por defecto 23).

## Supabase
1. **Usar el pooler (Supavisor)** en vez de la conexión directa `db.<proyecto>.supabase.co:5432`. La conexión directa es solo IPv6 salvo que se pague el complemento IPv4, y tiene pocas conexiones disponibles. Supabase → Project Settings → Database → Connection string:
   - **Session pooler (recomendado):** `Host=aws-0-<region>.pooler.supabase.com;Port=5432;Username=postgres.<proyecto>;Password=...;Database=postgres;SSL Mode=Require`
   - Transaction pooler (puerto 6543) también funciona: la API solo usa bloqueos `pg_advisory_xact_lock` (de transacción) y no deja estado de sesión.
2. **Contraseña fuera de git:** `appsettings.json` tiene la cadena con contraseña. Rotar la contraseña en Supabase y ponerla solo en la variable de entorno de Render.
3. **Índices** que conviene tener (consultas frecuentes):
   ```sql
   CREATE INDEX IF NOT EXISTS ix_ventas_fecha ON ventas (fecha);                 -- ventas del día
   CREATE INDEX IF NOT EXISTS ix_detalleventa_idventa ON detalleventa (idventa);
   CREATE INDEX IF NOT EXISTS ix_cuentas_abiertas_estado ON cuentas_abiertas (estado);
   -- Opcional: garantiza en la BD que no haya dos cuentas abiertas con la misma etiqueta
   CREATE UNIQUE INDEX IF NOT EXISTS uq_cuenta_abierta_etiqueta
       ON cuentas_abiertas (lower(etiqueta)) WHERE estado = 'abierta';
   ```
4. Revisar en Supabase → Advisors (Performance) si aparecen consultas lentas o índices faltantes.

## Cómo medir
- `curl -w "%{time_total}\n" https://la-micho-heladeria-backend.onrender.com/api/health` → tiempo de Render sin base.
- `.../api/health/db` → `baseDeDatosMs` es la latencia Render ↔ Supabase. Valores sanos: < 50 ms en la misma región; > 150 ms indica regiones distintas o conexión directa lenta.
