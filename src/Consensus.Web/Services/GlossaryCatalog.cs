using Consensus.Core.Simulation.Teaching;
using Microsoft.Extensions.Primitives;

namespace Consensus.Web.Services;

/// <summary>
/// wwwroot/learning/glossary.json, reloaded when the file changes. The browser reads the same
/// file for theatre captions, so both sides link the same terms.
/// </summary>
public sealed class GlossaryCatalog(IWebHostEnvironment environment, ILogger<GlossaryCatalog> logger)
{
    private const string File = "learning/glossary.json";
    private Glossary? glossary;
    private IChangeToken? token;

    public Glossary Current
    {
        get
        {
            if (glossary == null || token?.HasChanged == true)
            {
                token = environment.WebRootFileProvider.Watch(File);
                glossary = Load();
            }
            return glossary;
        }
    }

    private Glossary Load()
    {
        var file = environment.WebRootFileProvider.GetFileInfo(File);
        if (!file.Exists)
        {
            logger.LogWarning("Glossary {File} not found", File);
            return new Glossary([]);
        }
        try
        {
            using var reader = new StreamReader(file.CreateReadStream());
            var loaded = Glossary.Parse(reader.ReadToEnd());
            var errors = loaded.Validate().ToList();
            if (errors.Count > 0) logger.LogWarning("Glossary has {Count} problem(s): {Errors}", errors.Count, string.Join("; ", errors));
            return loaded;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Glossary {File} could not be read", File);
            return new Glossary([]);
        }
    }
}
