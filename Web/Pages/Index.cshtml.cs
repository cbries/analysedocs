using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AnalyseDocs.Web.Pages;

public sealed class IndexModel(IServiceProvider services) : PageModel
{
    private readonly AnalysisService service = services.GetRequiredService<AnalysisService>();

    public string? DefaultInputPath { get; private set; }
    public string? DefaultOutputPath { get; private set; }
    public string? DefaultPhotoInputPath { get; private set; }
    public string? DefaultPhotoOutputPath { get; private set; }
    public string? DockerWorkspacePath { get; private set; }
    public string? DefaultGalleryPath { get; private set; }

    public void OnGet()
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        DefaultInputPath = configuration["Paths:Input"];
        DefaultOutputPath = configuration["Paths:Output"];
        DefaultPhotoInputPath = configuration["Paths:PhotoInput"];
        DefaultPhotoOutputPath = configuration["Paths:PhotoOutput"];
        DockerWorkspacePath = configuration["Paths:DockerWorkspace"];
        DefaultGalleryPath = DefaultPhotoOutputPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AnalyseDocs", "Archiv", "Fotos_und_Videos");
    }

    public async Task<IActionResult> OnGetStatusAsync()
    {
        try { return new JsonResult(await service.SnapshotAsync()); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public IActionResult OnGetCount([FromQuery] string[]? inputs, string? input, string output)
    {
        try { return new JsonResult(new { count = AnalysisService.Count(inputs is { Length: > 0 } ? inputs : [input ?? ""], output) }); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public IActionResult OnGetDirectories(string? path)
    {
        try { return new JsonResult(DirectoryBrowser.List(path)); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnGetPhotoStatusAsync()
    {
        try { return new JsonResult(await services.GetRequiredService<PhotoService>().SnapshotAsync()); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnPostGalleryLoadAsync([FromBody] GalleryLoadRequest request)
    {
        try
        {
            return new JsonResult(await services.GetRequiredService<GalleryService>()
                .LoadAsync(request?.Path, HttpContext.RequestAborted, request?.Reuse == true));
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public IActionResult OnGetGallery(string indexId, int pageNumber = 1, int? year = null, int? month = null,
        string? from = null, string? to = null, string kind = "all", string order = "newest")
    {
        try
        {
            if (!ModelState.IsValid) throw new ArgumentException("Ungültiger Galerie-Filter.");
            return new JsonResult(services.GetRequiredService<GalleryService>()
                .List(indexId, pageNumber, year, month, from, to, kind, order));
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnGetGalleryMediaAsync(string indexId, int id, string variant = "original", bool download = false)
    {
        try
        {
            if (!ModelState.IsValid) throw new ArgumentException("Ungültiges Medium.");
            GalleryFile media = await services.GetRequiredService<GalleryService>()
                .MediaAsync(indexId, id, variant, HttpContext.RequestAborted);
            return new FileStreamResult(new FileStream(media.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess), media.ContentType)
            {
                EnableRangeProcessing = true,
                FileDownloadName = download ? media.Name : null
            };
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnPostGalleryPrepareAsync([FromBody] GalleryPrepareRequest request)
    {
        try
        {
            if (request is null || request.Variant is not ("image" or "video") || string.IsNullOrWhiteSpace(request.IndexId))
                throw new ArgumentException("Ungültige Medienvorschau.");
            await services.GetRequiredService<GalleryService>()
                .MediaAsync(request.IndexId, request.Id, request.Variant, HttpContext.RequestAborted);
            return new JsonResult(new { ready = true });
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnPostGalleryRejectAsync([FromBody] GalleryRejectRequest request)
    {
        try
        {
            if (!ModelState.IsValid) throw new ArgumentException("Ungültige Fotoauswahl.");
            return new JsonResult(await services.GetRequiredService<GalleryService>()
                .RejectAsync(request, HttpContext.RequestAborted));
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnPostPhotoPreviewAsync([FromBody] PhotoPreviewRequest request)
    {
        try { return new JsonResult(await services.GetRequiredService<PhotoService>().PreviewAsync(request)); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnPostPhotoCancelPreviewAsync()
    {
        try { return new JsonResult(await services.GetRequiredService<PhotoService>().CancelPreviewAsync()); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnPostPhotoApplyAsync([FromBody] PhotoApplyRequest request)
    {
        try { return new JsonResult(await services.GetRequiredService<PhotoService>().ApplyAsync(request)); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public IActionResult OnGetPlans()
    {
        try
        {
            string directory = Path.Combine(LocalStorage.DataDirectory, "plans");
            if (!Directory.Exists(directory)) return new JsonResult(Array.Empty<object>());
            var plans = Directory.EnumerateFiles(directory, "plan-*.json")
                .OrderByDescending(System.IO.File.GetLastWriteTimeUtc)
                .Select(path => new { path, modified = System.IO.File.GetLastWriteTimeUtc(path) });
            return new JsonResult(plans.ToArray());
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnGetRulesAsync()
    {
        try { return new JsonResult(await service.RulesAsync()); }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public async Task<IActionResult> OnGetDocumentAsync(int index)
    {
        try
        {
            string path = await service.SourceAsync(index);
            if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                string temporary = WordConverter.CreateTemporaryDirectory();
                try
                {
                    string pdf = await WordConverter.ConvertAsync(path, temporary, HttpContext.RequestAborted);
                    return File(await System.IO.File.ReadAllBytesAsync(pdf, HttpContext.RequestAborted), "application/pdf");
                }
                finally { Directory.Delete(temporary, recursive: true); }
            }
            return new FileStreamResult(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), "application/pdf")
            {
                EnableRangeProcessing = true
            };
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    public Task<IActionResult> OnPostStartAsync([FromBody] StartRequest request) =>
        ExecuteAsync(() => service.StartAsync(request));
    public Task<IActionResult> OnPostCancelAsync() => ExecuteAsync(service.CancelAsync);
    public Task<IActionResult> OnPostResumeAsync() => ExecuteAsync(service.ResumeAsync);
    public Task<IActionResult> OnPostLoadAsync([FromBody] LoadRequest request) =>
        ExecuteAsync(() => service.LoadAsync(request?.PlanPath ?? ""));
    public Task<IActionResult> OnPostDeletePlanAsync([FromBody] DeletePlanRequest request) =>
        ExecuteAsync(() => service.DeletePlanAsync(request?.PlanPath ?? "", request?.ExpectedPlanPath, request?.ExpectedPlanHash, true));
    public Task<IActionResult> OnPostSaveAsync([FromBody] EditRequest request) =>
        ExecuteAsync(() => service.SaveAsync(request));
    public Task<IActionResult> OnPostFillMissingDatesAsync([FromBody] PlanGuardRequest request) =>
        ExecuteAsync(() => service.FillMissingDatesAsync(request?.ExpectedPlanPath, request?.ExpectedPlanHash, true));
    public Task<IActionResult> OnPostApplyAsync([FromBody] ApplyRequest request) =>
        ExecuteAsync(() => service.ApplyAsync(request?.Move ?? false, request?.ExpectedPlanPath, request?.ExpectedPlanHash, true,
            request?.Output ?? ""));
    public Task<IActionResult> OnPostDeleteRuleAsync([FromBody] DeleteRuleRequest request) =>
        ExecuteAsync(() => service.DeleteRuleAsync(request));
    public Task<IActionResult> OnPostSaveCategoryAsync([FromBody] CategoryRequest request) =>
        ExecuteAsync(() => service.SaveCategoryAsync(request));
    public Task<IActionResult> OnPostDeleteCategoryAsync([FromBody] CategoryRequest request) =>
        ExecuteAsync(() => service.DeleteCategoryAsync(request));

    private async Task<IActionResult> ExecuteAsync(Func<Task> action)
    {
        try
        {
            await action();
            return new JsonResult(await service.SnapshotAsync());
        }
        catch (Exception ex) when (IsExpected(ex)) { return BadRequest(new { error = ex.Message }); }
    }

    private static bool IsExpected(Exception ex) => ex is ArgumentException or IOException
        or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException;
}
