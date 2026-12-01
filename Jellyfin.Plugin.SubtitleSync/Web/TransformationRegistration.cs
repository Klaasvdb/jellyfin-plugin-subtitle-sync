using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleSync.Web;

/// <summary>
/// Registers the index.html transformation with the File Transformation plugin (if installed).
/// </summary>
public class TransformationRegistration : IHostedService
{
    private static readonly Guid TransformationId = Guid.Parse("4f0b5d8e-6b2c-4a51-9d0e-2b6f1c7a9e31");
    private readonly ILogger<TransformationRegistration> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TransformationRegistration"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    public TransformationRegistration(ILogger<TransformationRegistration> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Register();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subtitle Sync: could not register the player button with File Transformation");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void Register()
    {
        var ftAssembly = AssemblyLoadContext.All
            .SelectMany(c => c.Assemblies)
            .FirstOrDefault(a => a.FullName?.Contains(".FileTransformation", StringComparison.Ordinal) ?? false);
        if (ftAssembly is null)
        {
            _logger.LogWarning("Subtitle Sync: the File Transformation plugin is not installed, so the player button is not available");
            return;
        }

        // File Transformation expects a Newtonsoft JObject; use the Newtonsoft assembly loaded next to it.
        var context = AssemblyLoadContext.GetLoadContext(ftAssembly);
        var newtonsoft = context?.Assemblies.FirstOrDefault(a => a.GetName().Name == "Newtonsoft.Json")
            ?? AssemblyLoadContext.All.SelectMany(c => c.Assemblies).FirstOrDefault(a => a.GetName().Name == "Newtonsoft.Json");
        var parse = newtonsoft?.GetType("Newtonsoft.Json.Linq.JObject")?.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
        var register = ftAssembly.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface")?.GetMethod("RegisterTransformation");
        if (parse is null || register is null)
        {
            _logger.LogWarning("Subtitle Sync: unsupported File Transformation version, the player button is not available");
            return;
        }

        var json = JsonSerializer.Serialize(new
        {
            id = TransformationId,
            // Must be exactly "index.html": File Transformation groups transformations per pattern and an exact
            // match wins over regexes. Because the pattern is also a regex it matches JS chunks such as
            // "session-login-index-html.123.chunk.js" too, so IndexTransformation only touches real HTML documents.
            fileNamePattern = "index.html",
            callbackAssembly = typeof(IndexTransformation).Assembly.FullName,
            callbackClass = typeof(IndexTransformation).FullName,
            callbackMethod = nameof(IndexTransformation.Transform)
        });

        register.Invoke(null, [parse.Invoke(null, [json])]);
        _logger.LogInformation("Subtitle Sync: player button registered with File Transformation");
    }
}
