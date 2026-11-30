using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

using Sanctuary.Core.Helpers;
using Sanctuary.Database;
using Sanctuary.Game;
using Sanctuary.WebAPI.Options;

namespace Sanctuary.WebAPI.Website;

public static partial class PlayerPages
{
    private const string PageFile = "player.html";

    public static void MapPlayerPages(this WebApplication app, IFileProvider websiteFiles)
    {
        app.MapGet("/player/{name}", (string name, HttpContext httpContext, IResourceManager resourceManager, GameNames gameNames,
            IOptionsMonitor<PluginOptions> pluginOptions, IDbContextFactory<DatabaseContext> dbContextFactory, CancellationToken cancellationToken) =>
            ServeAsync(name, httpContext, websiteFiles, resourceManager, gameNames, pluginOptions.CurrentValue, dbContextFactory, cancellationToken))
            .RequireRateLimiting(WebsiteSecurity.LookupPolicy);
    }

    public static string Slug(string firstName, string? lastName)
    {
        return string.IsNullOrWhiteSpace(lastName) ? firstName : firstName + "-" + lastName;
    }

    public static async Task<ulong?> FindCharacterIdAsync(DatabaseContext dbContext, string name, CancellationToken cancellationToken)
    {
        name = name.Trim();

        if (name.Length == 0 || name.Length > 40)
            return null;

        var separator = name.IndexOfAny(['-', '_', ' ', '.']);
        var first = (separator < 0 ? name : name[..separator]).ToLowerInvariant();
        var last = separator < 0 ? string.Empty : name[(separator + 1)..].ToLowerInvariant();

        if (first.Length == 0)
            return null;

        var query = dbContext.Characters.AsNoTracking().Where(x => x.FirstName.ToLower() == first);

        query = last.Length == 0
            ? query.Where(x => x.LastName == null || x.LastName == string.Empty)
            : query.Where(x => x.LastName != null && x.LastName.ToLower() == last);

        var ids = await query.Select(x => x.Id).ToListAsync(cancellationToken);

        return ids.Count == 0 ? null : ids.Min();
    }

    private static async Task<IResult> ServeAsync(
        string name,
        HttpContext httpContext,
        IFileProvider websiteFiles,
        IResourceManager resourceManager,
        GameNames gameNames,
        PluginOptions pluginOptions,
        IDbContextFactory<DatabaseContext> dbContextFactory,
        CancellationToken cancellationToken)
    {
        var page = websiteFiles.GetFileInfo(PageFile);

        if (!page.Exists)
            return Results.NotFound();

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var id = await FindCharacterIdAsync(dbContext, name, cancellationToken);

        if (id is null)
            return Results.NotFound();

        var character = await dbContext.Characters
            .AsNoTracking()
            .Where(x => x.Id == id.Value)
            .Select(x => new
            {
                x.Id,
                x.FirstName,
                x.LastName,
                x.Model,
                x.Gender,
                x.Created,
                x.ActiveProfileId,
                Level = x.Profiles.Where(p => p.Id == x.ActiveProfileId).Select(p => p.Level).FirstOrDefault(),
                Jobs = x.Profiles.Where(p => p.Level > 0).Select(p => new { p.Id, p.Level }).ToList(),
                Pets = x.Pets.Count,
                Mounts = x.Mounts.Count
            })
            .SingleAsync(cancellationToken);

        string html;

        using (var reader = new StreamReader(page.CreateReadStream()))
            html = await reader.ReadToEndAsync(cancellationToken);

        var fullName = string.IsNullOrWhiteSpace(character.LastName) ? character.FirstName : character.FirstName + " " + character.LastName;
        var race = resourceManager.Models.TryGetValue(character.Model, out var model) && model.RaceId == 2 ? "Pixie" : "Human";
        var gender = character.Gender == 1 ? "Male" : "Female";

        var details = new List<string> { $"Level {Math.Max(1, character.Level)} {race} {gender}" };

        if (gameNames.JobName(character.ActiveProfileId) is { } activeJob)
            details[0] += " " + activeJob;

        var jobCount = character.Jobs.Count(j => gameNames.JobName(j.Id) is not null);

        if (jobCount > 1)
            details.Add($"{jobCount} jobs");

        if (character.Pets > 0)
            details.Add(character.Pets == 1 ? "1 pet" : $"{character.Pets} pets");

        if (character.Mounts > 0)
            details.Add(character.Mounts == 1 ? "1 mount" : $"{character.Mounts} mounts");

        details.Add($"Playing since {character.Created:MMMM yyyy}");

        var baseUrl = SiteBase(httpContext, pluginOptions);
        var url = baseUrl + "/player/" + Uri.EscapeDataString(Slug(character.FirstName, character.LastName));
        var portraitPath = Path.Combine(PortraitStorage.GetCharacterDirectory(GuidHelper.GetPlayerGuid(character.Id)), "portrait.png");
        var hasPortrait = File.Exists(portraitPath);
        var image = hasPortrait
            ? $"{baseUrl}/website/characters/{character.Id}/portrait?v={File.GetLastWriteTimeUtc(portraitPath).Ticks / TimeSpan.TicksPerSecond}"
            : null;

        var title = fullName + " - Open Source Free Realms";

        html = TitleTag().Replace(html, "<title>" + WebUtility.HtmlEncode(title) + "</title>", 1);
        html = SetMeta(html, "property", "og:title", title);
        html = SetMeta(html, "property", "og:description", string.Join(" \u2022 ", details));
        html = SetMeta(html, "name", "description", string.Join(" \u2022 ", details));
        html = SetMeta(html, "property", "og:url", url);
        html = SetMeta(html, "name", "osfr-player", character.Id.ToString());

        if (image is not null)
        {
            html = SetMeta(html, "property", "og:image", image);
            html = SetMeta(html, "name", "twitter:card", "summary");
            html = ImageSize().Replace(html, string.Empty);
        }

        httpContext.Response.Headers.CacheControl = "no-cache";

        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static string SiteBase(HttpContext httpContext, PluginOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.PublicSiteUrl) && Uri.TryCreate(options.PublicSiteUrl, UriKind.Absolute, out var configured))
            return configured.GetLeftPart(UriPartial.Authority);

        return httpContext.Request.Scheme + "://" + httpContext.Request.Host.Value;
    }

    private static string SetMeta(string html, string attribute, string key, string value)
    {
        var pattern = new Regex("<meta\\s+" + attribute + "=\"" + Regex.Escape(key) + "\"\\s+content=\"[^\"]*\"\\s*/?>", RegexOptions.IgnoreCase);
        var tag = $"<meta {attribute}=\"{key}\" content=\"{WebUtility.HtmlEncode(value)}\">";

        return pattern.IsMatch(html) ? pattern.Replace(html, tag, 1) : html;
    }

    [GeneratedRegex("<title>[^<]*</title>", RegexOptions.IgnoreCase)]
    private static partial Regex TitleTag();

    [GeneratedRegex("\\s*<meta\\s+property=\"og:image:(width|height)\"\\s+content=\"[^\"]*\"\\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex ImageSize();
}
