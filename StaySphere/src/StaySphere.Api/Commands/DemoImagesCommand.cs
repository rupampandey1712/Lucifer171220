using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;

namespace StaySphere.Api.Commands;

/// <summary>
/// One-off command: <c>dotnet StaySphere.Api.dll generate-demo-images [--force] [--apply]</c>
/// (or <c>docker compose run --rm api generate-demo-images --apply</c>). Generates the demo illustrations with Gemini,
/// stores them with a manifest (re-runs only fill in what's missing) and, with --apply, swaps them onto the seeded listings.
/// </summary>
public static class DemoImagesCommand
{
    public const string Name = "generate-demo-images";

    public static async Task<int> RunAsync(IServiceProvider services, string[] options, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        if (sp.GetRequiredService<ITextToImageGenerator>().DisabledReason is { } disabled)
        {
            Console.Error.WriteLine(disabled);
            return 2;
        }

        var demo = sp.GetRequiredService<IDemoImageService>();
        Console.WriteLine($"Generating {DemoImageCatalog.All().Count} demo illustrations (existing ones are kept unless --force)…");
        var report = await demo.GenerateAsync(options.Contains("--force"), Console.WriteLine, ct);
        Console.WriteLine($"Generated {report.Generated}, already stored {report.Skipped}, failed {report.Failed.Count}.");
        foreach (var failure in report.Failed) Console.Error.WriteLine($"  failed: {failure}");

        if (options.Contains("--apply"))
        {
            var applied = await demo.ApplyAsync(ct);
            Console.WriteLine($"Applied to {applied.Listings} listings ({applied.Images} images) and {applied.Experiences} experiences.");
        }
        else
        {
            Console.WriteLine("Run again with --apply to use them on the existing demo listings (new seeds pick them up automatically).");
        }

        return report.Failed.Count == 0 ? 0 : 1;
    }
}
