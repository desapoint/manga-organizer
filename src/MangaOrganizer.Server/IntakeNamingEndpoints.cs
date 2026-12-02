using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MangaOrganizer.Server;

internal sealed record IntakeNamingChange(string? Pattern, IntakeNamingBlock?[]? Blocks);
internal sealed record IntakeRulesChange(IntakeRule?[]? Rules);

internal static class IntakeNamingEndpoints
{
    public static void MapIntakeNaming(this RouteGroupBuilder library)
    {
        var naming = library.MapGroup("/{id:guid}/intake-naming");
        library.MapGet("/{id:guid}/intake-rules", (Guid id, LibraryStore store) =>
            store.ReadIntakeNaming(id) is null ? Results.NotFound() : Results.Ok(store.ReadIntakeRules(id)));
        library.MapPut("/{id:guid}/intake-rules", async (Guid id, IntakeRulesChange change, LibraryStore store,
            HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context) || change.Rules is not { Length: <= 20 } rules ||
                rules.Any(rule => rule is null || rule.Field is not ("language" or "edition" or "series" or "tag") ||
                    string.IsNullOrWhiteSpace(rule.Value) || rule.Value.Length > 300 || rule.Value.Any(char.IsControl)
                    || rule.Destination == Guid.Empty))
                return Results.BadRequest(new { message = "Enter a value and target Library folder for each routing rule." });
            try
            {
                return store.SaveIntakeRules(id, rules.Select(rule => rule! with { Value = rule!.Value.Trim() }).ToArray())
                    ? Results.NoContent() : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { message = error.Message }); }
            catch (LibraryFolderBusyException error) { return Results.Conflict(new { message = error.Message }); }
        }).WithMetadata(new RequestSizeLimitAttribute(32 * 1024));
        naming.MapGet("", (Guid id, LibraryStore store) =>
        {
            if (store.ReadIntakeNaming(id) is not { } pattern) return Results.NotFound();
            var blocks = IntakeNaming.ReadBlocks(pattern);
            var preview = IntakeNaming.Examples(blocks);
            return Results.Ok(new
            {
                pattern = IntakeNaming.ValidPattern(pattern) ? pattern : null, defaultPattern = IntakeNaming.DefaultPattern,
                blocks, defaultBlocks = IntakeNaming.DefaultBlocks, fields = IntakeNaming.Fields, preview.Example,
                preview.ExampleWithoutOptionalFields
            });
        });
        naming.MapGet("/preview", (Guid id, string? pattern, LibraryStore store) =>
            store.ReadIntakeNaming(id) is null ? Results.NotFound()
            : IntakeNaming.ValidPattern(pattern) ? Results.Ok(IntakeNaming.Examples(IntakeNaming.ReadBlocks(pattern!))) : InvalidPattern());
        naming.MapPost("/preview", (Guid id, IntakeNamingChange change, LibraryStore store) =>
            store.ReadIntakeNaming(id) is null ? Results.NotFound() : CheckBlocks(change, out var preview) ?? Results.Ok(preview))
            .WithMetadata(new RequestSizeLimitAttribute(64 * 1024));
        naming.MapPut("", async (Guid id, IntakeNamingChange change, LibraryStore store, HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            if (change.Blocks is not null)
            {
                if (CheckBlocks(change, out _) is { } invalid) return invalid;
            }
            else if (!IntakeNaming.ValidPattern(change.Pattern)) return InvalidPattern();
            var pattern = change.Blocks is { } blocks ? IntakeNaming.EncodeBlocks(blocks) : change.Pattern!;
            try
            {
                return store.SaveIntakeNaming(id, pattern) ? Results.NoContent() : Results.NotFound();
            }
            catch (LibraryFolderBusyException error)
            {
                return Results.Conflict(new { message = error.Message });
            }
        }).WithMetadata(new RequestSizeLimitAttribute(64 * 1024));
    }

    private static IResult? CheckBlocks(IntakeNamingChange change, out IntakeNamingPreview? preview)
    {
        preview = null;
        if (change.Pattern is not null || !IntakeNaming.ValidBlocks(change.Blocks)) return InvalidPattern();
        preview = IntakeNaming.Examples(change.Blocks!.Select(block => block!).ToArray());
        return preview.Example.Contains('/') && preview.ExampleWithoutOptionalFields.Contains('/') ? null
            : Results.BadRequest(new { message = "The example filename is too long or empty. Shorten the text or remove a block." });
    }

    private static IResult InvalidPattern() => Results.BadRequest(new
    {
        message = "Include Series title or Original filename and use filename-safe text in each block."
    });
}
