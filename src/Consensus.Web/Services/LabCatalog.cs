using Consensus.Core.Simulation.Teaching;
using Microsoft.Extensions.Primitives;

namespace Consensus.Web.Services;

/// <summary>
/// The guided labs in wwwroot/labs, validated on load and reloaded when a file changes,
/// so a teacher can edit or add a lab without restarting the host.
/// </summary>
public sealed class LabCatalog(IWebHostEnvironment environment, ILogger<LabCatalog> logger)
{
    private const string Folder = "labs";
    private IReadOnlyList<LabDefinition>? labs;
    private IChangeToken? token;

    public IReadOnlyList<LabDefinition> All
    {
        get
        {
            if (labs == null || token?.HasChanged == true)
            {
                token = environment.WebRootFileProvider.Watch($"{Folder}/*.json");
                labs = Load();
            }
            return labs;
        }
    }

    public LabDefinition? Find(string id) => All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    private List<LabDefinition> Load()
    {
        var found = new List<LabDefinition>();
        foreach (var file in environment.WebRootFileProvider.GetDirectoryContents(Folder))
        {
            if (file.IsDirectory || !file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var reader = new StreamReader(file.CreateReadStream());
                var lab = LabDefinition.Parse(reader.ReadToEnd());
                var errors = lab.Validate().ToList();
                if (errors.Count > 0)
                {
                    logger.LogWarning("Lab {File} skipped: {Errors}", file.Name, string.Join("; ", errors));
                    continue;
                }
                found.Add(lab);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Lab {File} could not be read", file.Name);
            }
        }
        return found.OrderBy(l => l.Order).ThenBy(l => l.Title).ToList();
    }
}
