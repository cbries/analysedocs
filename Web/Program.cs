using AnalyseDocs.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args);
builder.WebHost.UseUrls("http://127.0.0.1:5185");
builder.Services.AddRazorPages();
builder.Services.AddAntiforgery(options => options.HeaderName = "RequestVerificationToken");
builder.Services.AddSingleton<AccessPolicy>();
builder.Services.AddSingleton<LearningStore>();
builder.Services.AddSingleton<AnalysisService>();
builder.Services.AddSingleton<PhotoService>();
builder.Services.AddSingleton<GalleryService>();

var app = builder.Build();
var access = app.Services.GetRequiredService<AccessPolicy>();
if (access.AllowedNetworks.Count > 0)
    app.Logger.LogWarning("Zugriff ohne Anmeldung zusätzlich aus folgenden Netzen erlaubt: {Networks}", string.Join(", ", access.AllowedNetworks));
app.Use(async (context, next) =>
{
    if (!access.IsAllowed(context.Connection.RemoteIpAddress, context.Request.Host.Host))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync($"Zugriff nicht erlaubt: Absender {context.Connection.RemoteIpAddress} mit Host „{context.Request.Host.Host}“. "
            + "Erlaubt sind lokale Aufrufe über 127.0.0.1/localhost sowie konfigurierte Netze und Host-Namen (Access:AllowedNetworks, Access:AllowedHosts).");
        return;
    }
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "SAMEORIGIN";
    context.Response.Headers.CacheControl = "no-cache, no-store";
    context.Response.Headers.Pragma = "no-cache";
    await next();
});
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error");
app.UseStaticFiles();
app.UseRouting();
app.MapRazorPages();
app.Run();
