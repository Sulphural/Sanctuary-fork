using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using Sanctuary.Game;
using Sanctuary.Game.Helpers;

namespace Sanctuary.WebAPI.Website;

public sealed class GameNames
{
    private readonly ILogger<GameNames> _logger;
    private readonly IResourceManager _resourceManager;
    private readonly Lazy<Dictionary<int, string>> _jobs;
    private readonly Lazy<Dictionary<int, string>> _mounts;
    private readonly Lazy<Dictionary<int, int>> _mountItems;

    public GameNames(ILogger<GameNames> logger, IResourceManager resourceManager)
    {
        _logger = logger;
        _resourceManager = resourceManager;
        _jobs = new Lazy<Dictionary<int, string>>(() => LoadComments("Profiles.json"));
        _mounts = new Lazy<Dictionary<int, string>>(() => LoadComments("Mounts.json"));
        _mountItems = new Lazy<Dictionary<int, int>>(LoadMountItems);
    }

    public string? JobName(int profileId) => _jobs.Value.TryGetValue(profileId, out var name) ? name : null;

    public int JobBadge(int profileId) => _resourceManager.Profiles.TryGetValue(profileId, out var profile) ? profile.BadgeImageSet : 0;

    public string MountName(int mountId) => _mounts.Value.TryGetValue(mountId, out var name) ? name : $"Mount {mountId}";

    public int? MountItem(int mountId) => _mountItems.Value.TryGetValue(mountId, out var item) ? item : null;

    private Dictionary<int, int> LoadMountItems()
    {
        return _resourceManager.ClientItemDefinitions.Values
            .Where(x => x.Type == ItemDefinitionHelper.MountItemType && x.Param1 != 0)
            .GroupBy(x => x.Param1)
            .ToDictionary(x => x.Key, x => x.Min(item => item.Id));
    }

    private Dictionary<int, string> LoadComments(string file)
    {
        var names = new Dictionary<int, string>();
        var path = Path.Combine(ResourceManager.BaseDirectory, file);

        if (!File.Exists(path))
            return names;

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (!element.TryGetProperty("Id", out var idElement) || !idElement.TryGetInt32(out var id))
                    continue;

                if (element.TryGetProperty("Comment", out var comment) && comment.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(comment.GetString()))
                    names.TryAdd(id, comment.GetString()!.Trim());
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read names from {File}.", path);
        }

        return names;
    }
}
