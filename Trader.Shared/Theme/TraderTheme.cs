using MudBlazor;
using Trader.Shared.Services;

namespace Trader.Shared.Theme;

public static class TraderTheme
{
    public const string BodyFont = "Instrument Sans";
    public const string DisplayFont = "Fraunces";

    public static MudTheme Create(AccentOption accent) => new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = accent.Light,
            PrimaryContrastText = "#FFFFFF",
            Secondary = "#6B6F66",
            Success = "#1F8A5B",
            Error = "#C23B30",
            Warning = "#B7791F",
            Info = "#2C6EA8",
            Background = "#F5F2EA",
            BackgroundGray = "#EDE8DB",
            Surface = "#FFFEFB",
            AppbarBackground = "#F5F2EA",
            AppbarText = "#171916",
            DrawerBackground = "#FBF9F3",
            DrawerText = "#3C3F37",
            TextPrimary = "#171916",
            TextSecondary = "#686B62",
            ActionDefault = "#55584F",
            LinesDefault = "#E3DDCE",
            LinesInputs = "#CFC8B6",
            TableLines = "#E8E2D3",
            Divider = "#E3DDCE"
        },
        PaletteDark = new PaletteDark
        {
            Primary = accent.Dark,
            PrimaryContrastText = "#14110A",
            Secondary = "#A3A89C",
            Success = "#58C08F",
            Error = "#E8776D",
            Warning = "#E0A94A",
            Info = "#7FA8D6",
            Background = "#0B0D0C",
            BackgroundGray = "#101312",
            Surface = "#131716",
            AppbarBackground = "#0B0D0C",
            AppbarText = "#ECE7DA",
            DrawerBackground = "#0D100F",
            DrawerText = "#B3B6AC",
            TextPrimary = "#ECE7DA",
            TextSecondary = "#9A9D94",
            ActionDefault = "#B3B6AC",
            LinesDefault = "#222A27",
            LinesInputs = "#33403B",
            TableLines = "#1D2421",
            Divider = "#222A27"
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "12px",
            DrawerWidthLeft = "260px",
            AppbarHeight = "60px"
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = [BodyFont, "Segoe UI", "Roboto", "sans-serif"], LetterSpacing = "0" },
            H1 = Display("3rem", "1.1", "-.02em"),
            H2 = Display("2.4rem", "1.12", "-.02em"),
            H3 = Display("2rem", "1.15", "-.015em"),
            H4 = Display("1.85rem", "1.18", "-.015em"),
            H5 = Display("1.4rem", "1.25", "-.01em"),
            H6 = Display("1.12rem", "1.3", "-.005em"),
            Button = new ButtonTypography { FontFamily = [BodyFont, "Segoe UI", "sans-serif"], FontWeight = "600", TextTransform = "none", LetterSpacing = ".01em" }
        }
    };

    private static H4Typography Display(string size, string lineHeight, string spacing) => new()
    {
        FontFamily = [DisplayFont, "Georgia", "serif"],
        FontSize = size,
        FontWeight = "500",
        LineHeight = lineHeight,
        LetterSpacing = spacing
    };
}
