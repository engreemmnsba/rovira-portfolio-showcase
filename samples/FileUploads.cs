// Sample from rovira.dev (ASP.NET Core portfolio site + admin panel) by Reem Mansour.
// File uploads (APK / desktop builds): configurable size and extension limits, random stored names outside wwwroot,
// path-traversal guard, audit entry, and range-enabled downloads. Excerpts from four files.

// ===== Options/UploadOptions.cs =====
namespace RoviraPortfolio.Options;

public class UploadOptions
{
    public const string SectionName = "Uploads";

    /// <summary>0 or less means unlimited (subject to reverse proxy limits).</summary>
    public long MaxUploadBytes { get; set; } = 0;
    /// <summary>Optional extension allow-list (example: [".apk",".exe"]). Empty = allow all.</summary>
    public string[] AllowedExtensions { get; set; } = [];
}

// ===== Areas/Admin/Controllers/ProjectsController.cs (excerpt) =====
    private async Task<bool> TryAddUploadAsync(int projectId, string platform, IFormFile? file, string? label,
        CancellationToken cancellationToken)
    {
        if (file is not { Length: > 0 }) return true;

        var opts = uploadOptions.Value;
        if (opts.MaxUploadBytes > 0 && file.Length > opts.MaxUploadBytes)
        {
            ModelState.AddModelError("",
                $"حجم الملف ({file.FileName}) يتجاوز الحد ({opts.MaxUploadBytes / 1024 / 1024} ميجابايت).");
            return false;
        }

        var ext = Path.GetExtension(file.FileName);
        if (opts.AllowedExtensions.Length > 0
            && !opts.AllowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError("", $"امتداد الملف ({ext}) غير مسموح.");
            return false;
        }

        await using var stream = file.OpenReadStream();
        var stored = await files.SaveFileAsync(stream, file.FileName, cancellationToken).ConfigureAwait(false);
        var display = string.IsNullOrWhiteSpace(label) ? file.FileName : label.Trim();
        db.ProjectDownloads.Add(new ProjectDownload
        {
            ProjectId = projectId,
            Platform = platform,
            DisplayName = display,
            StoredFileName = stored,
            ContentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
            SizeBytes = file.Length,
            CreatedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await audit.LogAsync("upload_file", nameof(Project), $"#{projectId} {platform}:{display}", cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

// ===== Services/LocalApkStorageService.cs =====
namespace RoviraPortfolio.Services;

public class LocalApkStorageService(IWebHostEnvironment env, ILogger<LocalApkStorageService> log) : IFileStorageService
{
    private string StorageDir => Path.Combine(env.ContentRootPath, "App_Data", "uploads", "files");
    private string LegacyStorageDir => Path.Combine(env.ContentRootPath, "App_Data", "uploads", "apk");

    public async Task<string> SaveFileAsync(Stream stream, string originalName, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(StorageDir);
        var ext = Path.GetExtension(originalName);
        if (string.IsNullOrEmpty(ext)) ext = ".bin";
        var name = $"{Guid.NewGuid():N}{ext}";
        var path = Path.Combine(StorageDir, name);
        await using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
            FileOptions.Asynchronous);
        await stream.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
        log.LogInformation("Saved upload {Stored} from {Original}", name, originalName);
        return name;
    }

    public Stream OpenRead(string storedFileName)
    {
        if (storedFileName.Contains("..", StringComparison.Ordinal))
            throw new FileNotFoundException();

        var path = Path.Combine(StorageDir, storedFileName);
        if (File.Exists(path))
            return File.OpenRead(path);

        var legacyPath = Path.Combine(LegacyStorageDir, storedFileName);
        if (File.Exists(legacyPath))
            return File.OpenRead(legacyPath);

        throw new FileNotFoundException();
    }

    public bool Delete(string storedFileName)
    {
        var path = Path.Combine(StorageDir, storedFileName);
        if (storedFileName.Contains("..", StringComparison.Ordinal)) return false;
        if (File.Exists(path))
        {
            File.Delete(path);
            return true;
        }

        var legacyPath = Path.Combine(LegacyStorageDir, storedFileName);
        if (!File.Exists(legacyPath)) return false;
        File.Delete(legacyPath);
        return true;
    }
}

// ===== Controllers/WorksController.cs (excerpt) =====
    [HttpGet("download/{id:int}")]
    public async Task<IActionResult> Download(int id, CancellationToken cancellationToken)
    {
        var row = await db.ProjectDownloads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (row is null) return NotFound();

        Stream stream;
        try
        {
            stream = files.OpenRead(row.StoredFileName);
        }
        catch (FileNotFoundException)
        {
            return NotFound();
        }

        return File(stream, row.ContentType, row.DisplayName, enableRangeProcessing: true);
    }
