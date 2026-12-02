using FerreteriaAPI.Models;
using FerreteriaAPI.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Cliente por defecto (id 23 "Consumidor Final - La Micho Heladería"), configurable con ClienteGenerico:IdPorDefecto
ClienteGenerico.Configurar(builder.Configuration);

// Configuración para que Render asigne el puerto dinámico correctamente
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// Configuración de controladores y manejo de ciclos de referencias JSON (Evita bucles infinitos en .Include)
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
    });

// Compresión Brotli/Gzip de las respuestas JSON (menos bytes entre Render y el navegador)
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = "La Micho Heladería API", Version = "v1" }));

// Política CORS para permitir peticiones desde el frontend
builder.Services.AddCors(options =>
{
    options.AddPolicy("AngularPolicy", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod()
              // Permite que el frontend lea si la venta fue una repetición idempotente
              .WithExposedHeaders(IdempotenciaVentas.CabeceraRepeticion);
    });
});

// ==========================================
// REGISTRO DEL CONTEXTO
// (Sin EnableRetryOnFailure para permitir transacciones manuales limpias con Npgsql)
// ==========================================
// Pool, keepalive y timeouts ajustados para Render ↔ Supabase (Services/ConexionBd.cs). Solo se
// completan los parámetros que la cadena no trae; la cadena de Render manda.
var cadenaConexion = ConexionBd.Ajustar(builder.Configuration.GetConnectionString("DefaultConnection"));

builder.Services.AddDbContext<FerreteriaContext>(options =>
    options.UseNpgsql(
        cadenaConexion,
        npgsqlOptions =>
        {
            npgsqlOptions.CommandTimeout(50); // Margen de segundos para evitar timeouts de red con Supabase
            npgsqlOptions.EnableRetryOnFailure(
                maxRetryCount:5,
                maxRetryDelay: TimeSpan.FromSeconds(10),
                errorCodesToAdd: null

            );
        }
    ));

// Hash de contraseñas (PBKDF2 con HMAC-SHA512, sal aleatoria por usuario)
builder.Services.AddScoped<IPasswordHasher<Usuarios>, PasswordHasher<Usuarios>>();

// ==========================================
// AUTENTICACIÓN (JWT Bearer)
// Todos los endpoints exigen un token válido salvo los marcados con [AllowAnonymous] (Login, /salud).
// ==========================================
builder.Services.AddSingleton<TokensJwt>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<TokensJwt>((opciones, tokens) =>
    {
        opciones.MapInboundClaims = false; // conserva los nombres "sub", "email", "rol"
        opciones.TokenValidationParameters = tokens.ParametrosValidacion();
    });
builder.Services.AddAuthorization(opciones =>
{
    opciones.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

// SMS: cola en memoria + envío en segundo plano (no bloquea la respuesta de la venta)
builder.Services.AddHttpClient("twilio");
builder.Services.AddSingleton<ColaSms>();
builder.Services.AddHostedService<EnvioSmsService>();

// Limpieza periódica de las claves de idempotencia de ventas (vencen a los 15 minutos)
builder.Services.AddHostedService<LimpiezaIdempotenciaService>();

var app = builder.Build();

app.UseResponseCompression();

// Las respuestas de la API nunca deben salir de una caché (navegador, proxy de Render/CDN):
// tras guardar, el frontend vuelve a pedir los listados y debe recibir siempre el estado actual.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            context.Response.Headers.Pragma = "no-cache";
            return Task.CompletedTask;
        });
    }
    await next();
});

// Configure the HTTP request pipeline.
// Habilitamos Swagger de manera global para que funcione perfecto en Render
app.UseSwagger();
app.UseSwaggerUI();

// Redirige la raíz "/" directamente a la interfaz de Swagger
app.MapGet("/", async context =>
{
    context.Response.Redirect("/swagger");
    await Task.CompletedTask;
}).AllowAnonymous();

// Ping liviano (sin base de datos): el login lo llama al abrirse para despertar a Render
// mientras el usuario escribe sus credenciales.
app.MapGet("/salud", () => Results.Ok(new { estado = "ok" })).AllowAnonymous();

// Mismo ping en la ruta convencional (health check de Render / monitores externos). Sin base de datos.
app.MapGet("/api/health", () => Results.Ok(new { estado = "ok", hora = DateTime.UtcNow })).AllowAnonymous();

// Diagnóstico de latencia hacia Supabase: un "SELECT 1" medido. Útil para comparar conexión directa
// vs. pooler; no lo use como health check de Render (despertaría la base en cada sondeo).
app.MapGet("/api/health/db", async (FerreteriaContext db, CancellationToken ct) =>
{
    var reloj = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
        return Results.Ok(new { estado = "ok", baseDeDatosMs = reloj.ElapsedMilliseconds });
    }
    catch (Exception)
    {
        return Results.Json(new { estado = "sin conexión a la base de datos", baseDeDatosMs = reloj.ElapsedMilliseconds }, statusCode: 503);
    }
}).AllowAnonymous();


app.UseHttpsRedirection();
app.UseCors("AngularPolicy");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Tareas de arranque contra Supabase EN SEGUNDO PLANO, después de abrir el puerto: antes se esperaban
// antes de app.Run() y retrasaban cada arranque en frío de Render (la primera petición esperaba a la BD).
// De paso abren la primera conexión del pool, así la primera venta no paga el saludo TLS.
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    app.Logger.LogInformation("Base de datos: {Conexion}", ConexionBd.Describir(cadenaConexion));

    // Crea la tabla idempotencia_ventas en Supabase si aún no existe
    await IdempotenciaVentas.AsegurarTablaAsync(app.Services, app.Logger);

    // Comprueba que exista el cliente por defecto (módulo de clientes deshabilitado). Ya no lo crea:
    // el registro id 23 se creó a mano en Supabase y crear otro duplicaría el "Consumidor Final".
    // await ClienteGenerico.AsegurarAsync(app.Services, app.Logger);
    await ClienteGenerico.VerificarAsync(app.Services, app.Logger);
}));

app.Run();