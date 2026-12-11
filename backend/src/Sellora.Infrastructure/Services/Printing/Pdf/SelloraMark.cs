namespace Sellora.Infrastructure.Services.Printing.Pdf;

/// <summary>
/// The Sellora "S" mark for the "Powered by Sellora" print footer, same drawing as <c>frontend/public/favicon.svg</c>. Flat colours only (print-safe):
/// the teal tile on A4 / A5, a one-colour black tile on thermal paper.
/// </summary>
internal static class SelloraMark
{
    public const string PoweredByText = "Powered by Sellora";

    private const string Strokes =
        "<path d=\"M43 18H27a6.5 6.5 0 0 0 0 13h5\" fill=\"none\" stroke=\"#fff\" stroke-width=\"6.5\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>" +
        "<path d=\"M32 31h5a6.5 6.5 0 0 1 0 13H21\" fill=\"none\" stroke=\"#fff\" stroke-width=\"6.5\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>";

    public const string Colour = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\"><rect width=\"64\" height=\"64\" rx=\"15\" fill=\"#0d7f8c\"/>" + Strokes + "</svg>";

    public const string Mono = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\"><rect width=\"64\" height=\"64\" rx=\"15\" fill=\"#000\"/>" + Strokes + "</svg>";
}
