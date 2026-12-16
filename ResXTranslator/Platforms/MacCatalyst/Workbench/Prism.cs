using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The colors and materials of the Mac interface. Warm colors always mean the
/// source, cool colors always mean the translation, and indigo means the engine.
/// </summary>
static class Prism
{
    /// <summary>The number of light strands, equal to the highest request limit.</summary>
    public const int StrandCount = LlmSettings.MaximumConcurrency;

    public static readonly UIColor Coral = FromHex(0xFF4F78);
    public static readonly UIColor Amber = FromHex(0xFFB31A);
    public static readonly UIColor Mint = FromHex(0x36E5AF);
    public static readonly UIColor Blue = FromHex(0x2AA7FF);
    public static readonly UIColor Violet = FromHex(0x7D72FF);

    /// <summary>Fills behind white text.</summary>
    public static readonly UIColor Indigo = Dynamic(0x4A35D6, 0x6A56F5);

    /// <summary>Text and symbols. Both values pass 4.5:1 on the canvas.</summary>
    public static readonly UIColor IndigoText = Dynamic(0x4A35D6, 0xA99DFF);

    public static readonly UIColor Canvas = Dynamic(0xFFFFFF, 0x1B1B21);
    /// <summary>The fill of a card or a field on the side panes. It lets their color through.</summary>
    public static readonly UIColor Well = UIColor.FromDynamicProvider(traits =>
        traits.UserInterfaceStyle == UIUserInterfaceStyle.Dark
            ? UIColor.White.ColorWithAlpha(0.08f)
            : UIColor.White.ColorWithAlpha(0.62f));

    public static readonly UIColor Success = Dynamic(0x0F7F58, 0x4FE0A8);
    public static readonly UIColor Warning = Dynamic(0x945200, 0xFFBE5C);
    public static readonly UIColor Danger = Dynamic(0xC1272D, 0xFF7B7B);

    /// <summary>The first color of a new translation, before it settles to the label color.</summary>
    public static readonly UIColor FreshText = Dynamic(0x0078C8, 0x6FD0FF);

    /// <summary>The color of one strand, from mint through blue to violet.</summary>
    public static UIColor Strand(int index)
    {
        var position = (nfloat)Math.Clamp(index, 0, StrandCount - 1) / (StrandCount - 1);
        return position < 0.62f
            ? Mix(Mint, Blue, position / 0.62f)
            : Mix(Blue, Violet, (position - 0.62f) / 0.38f);
    }

    static UIColor Mix(UIColor from, UIColor to, nfloat amount)
    {
        from.GetRGBA(out var red, out var green, out var blue, out _);
        to.GetRGBA(out var toRed, out var toGreen, out var toBlue, out _);
        return UIColor.FromRGB(
            red + (toRed - red) * amount,
            green + (toGreen - green) * amount,
            blue + (toBlue - blue) * amount);
    }

    static UIColor FromHex(int hex) =>
        UIColor.FromRGB((hex >> 16) & 0xFF, (hex >> 8) & 0xFF, hex & 0xFF);

    static UIColor Dynamic(int light, int dark)
    {
        var lightColor = FromHex(light);
        var darkColor = FromHex(dark);
        return UIColor.FromDynamicProvider(traits =>
            traits.UserInterfaceStyle == UIUserInterfaceStyle.Dark ? darkColor : lightColor);
    }

    /// <summary>
    /// Runs when the window changes between light and dark. Layer colors and the
    /// light scene need it, because only view colors adapt on their own.
    /// </summary>
    /// <param name="changed">Use a static method. A captured view would never be released.</param>
    public static void ObserveAppearance<TView>(TView view, Action<TView> changed)
        where TView : UIView
    {
        if (OperatingSystem.IsMacCatalystVersionAtLeast(17))
        {
            view.RegisterForTraitChanges<UITraitUserInterfaceStyle>((environment, _) =>
            {
                if (environment is TView target)
                {
                    changed(target);
                }
            });
        }
    }

    // ---------------------------------------------------------------- Material

    /// <summary>Liquid Glass on macOS 26 and later. The system blur before that.</summary>
    public static UIVisualEffect CreateGlass(UIColor? tint = null, bool interactive = false)
    {
        if (OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            var glass = UIGlassEffect.Create(UIGlassEffectStyle.Regular);
            glass.TintColor = tint;
            glass.Interactive = interactive;
            return glass;
        }

        return UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemMaterial);
    }

    public static void SetCornerRadius(UIView view, nfloat radius)
    {
        if (OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            view.CornerConfiguration = UICornerConfiguration.CreateUniformCorners(
                UICornerRadius.CreateFixed(radius));
            return;
        }

        view.Layer.CornerRadius = radius;
        view.Layer.CornerCurve = CACornerCurve.Continuous;
        view.ClipsToBounds = true;
    }

    // -------------------------------------------------------------------- Text

    public static UILabel CreateLabel(nfloat size, UIFontWeight weight, UIColor color, string text = "") => new()
    {
        Font = UIFont.SystemFontOfSize(size, weight)!,
        TextColor = color,
        Text = text
    };

    /// <summary>Digits keep one width, so a counter does not move while it changes.</summary>
    public static UILabel CreateCounterLabel(nfloat size, UIFontWeight weight, UIColor color) => new()
    {
        Font = UIFont.MonospacedDigitSystemFontOfSize(size, weight)!,
        TextColor = color
    };

    public static UIImage? Symbol(string name, nfloat size, UIImageSymbolWeight weight = UIImageSymbolWeight.Medium) =>
        UIImage.GetSystemImage(name, UIImageSymbolConfiguration.Create(size, weight));

    // ----------------------------------------------------------------- Buttons

    public static UIButton CreateButton(string title, bool isProminent, Action action, string? symbol = null)
    {
        UIButtonConfiguration configuration;

        if (OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            configuration = isProminent
                ? UIButtonConfiguration.ProminentGlassButtonConfiguration
                : UIButtonConfiguration.GlassButtonConfiguration;
        }
        else
        {
            configuration = isProminent
                ? UIButtonConfiguration.FilledButtonConfiguration
                : UIButtonConfiguration.GrayButtonConfiguration;
        }

        configuration.CornerStyle = UIButtonConfigurationCornerStyle.Capsule;
        configuration.Title = title;
        configuration.Image = symbol is null ? null! : Symbol(symbol, 12)!;
        configuration.ImagePadding = 6;

        if (isProminent)
        {
            configuration.BaseBackgroundColor = Indigo;
            configuration.BaseForegroundColor = UIColor.White;
        }

        return CreateButton(configuration, action);
    }

    /// <summary>A flat button for a panel that already has a material.</summary>
    public static UIButton CreateQuietButton(string title, Action action, string? symbol = null)
    {
        var configuration = UIButtonConfiguration.GrayButtonConfiguration;
        configuration.CornerStyle = UIButtonConfigurationCornerStyle.Capsule;
        configuration.Title = title;
        configuration.Image = symbol is null ? null! : Symbol(symbol, 11)!;
        configuration.ImagePadding = 5;
        configuration.BaseForegroundColor = UIColor.Label;
        configuration.BaseBackgroundColor = UIColor.SecondarySystemFill;
        return CreateButton(configuration, action);
    }

    static UIButton CreateButton(UIButtonConfiguration configuration, Action action)
    {
        var button = UIButton.GetButton(configuration, UIAction.Create(_ => action()));

        // The Mac style ignores the glass configurations and custom heights.
        button.PreferredBehavioralStyle = UIBehavioralStyle.Pad;
        return button;
    }

    public static void SetButtonFont(UIButton button, nfloat size, UIFontWeight weight)
    {
        if (button.Configuration is not { } configuration)
        {
            return;
        }

        configuration.TitleTextAttributesTransformer = attributes =>
        {
            var updated = new NSMutableDictionary(attributes)
            {
                [UIStringAttributeKey.Font] = UIFont.SystemFontOfSize(size, weight)!
            };
            return updated;
        };
        button.Configuration = configuration;
    }
}
