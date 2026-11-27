using System.Reflection;
using Scalar.AspNetCore;

namespace AlfaVovremya.Api;

/// <summary>
/// Оформление /docs в стилистике кабинетов: шапка со знаком и Альфакотом, тёмное меню, красный акцент.
/// Стили, шапка и картинки вшиты в сборку (папка DocsBrand) и отдаются с /docs/brand — без зависимости от веб-контейнера.
/// </summary>
public static class ApiDocsBrand
{
    private const string Prefix = "AlfaVovremya.Api.DocsBrand.";
    private static readonly Dictionary<string, string> Assets = new()
    {
        ["alfakot-hello-wave.webp"] = "image/webp",
        ["alfakot-hello.webp"] = "image/webp",
        ["alfakot-face.webp"] = "image/webp",
        ["favicon.svg"] = "image/svg+xml",
    };

    public static ScalarOptions WithAlfaBrand(this ScalarOptions o) =>
        o.WithTheme(ScalarTheme.None)
            .ForceLightMode()
            .HideDarkModeToggle()
            .HideDeveloperTools()
            .DisableAgent()
            .DisableMcp()
            .DisableTelemetry()
            .DisableDefaultFonts()
            .WithFavicon("/docs/brand/favicon.svg")
            .WithCustomCss(ReadText("docs.css"))
            .AddHeaderContent(ReadText("header.html"));

    public static void MapApiDocsBrand(this IEndpointRouteBuilder app)
    {
        app.MapGet("/docs/brand/{file}", (string file) =>
            Assets.TryGetValue(file, out var type) && Read(file) is { } bytes
                ? Results.Bytes(bytes, type)
                : Results.NotFound())
            .ExcludeFromDescription();
    }

    private static string ReadText(string name) =>
        System.Text.Encoding.UTF8.GetString(Read(name) ?? throw new InvalidOperationException($"Нет ресурса {name}"));

    private static byte[]? Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Prefix + name);
        if (stream is null) return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
