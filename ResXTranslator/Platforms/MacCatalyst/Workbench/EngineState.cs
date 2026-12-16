using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>The words and the lamp for each connection state.</summary>
static class EngineState
{
    static readonly NSString PulseKey = new("pulse");

    public static (UIColor Color, string Text) Describe(LlmConnectionState state) => state switch
    {
        LlmConnectionState.Checking => (UIColor.SecondaryLabel, "Checking…"),
        LlmConnectionState.Connected => (Prism.Success, "Connected"),
        LlmConnectionState.Unverified => (Prism.Warning, "Couldn't verify"),
        LlmConnectionState.NeedsAttention => (Prism.Danger, "Needs attention"),
        _ => (UIColor.TertiaryLabel, "Not connected")
    };

    public static void ApplyLamp(UIView lamp, UIColor color, LlmConnectionState state)
    {
        Motion.Fade(() => lamp.BackgroundColor = color, duration: 0.3);
        lamp.Layer.RemoveAnimation(PulseKey);
        var isLit = state == LlmConnectionState.Connected;
        lamp.Layer.ShadowColor = color.CGColor;
        lamp.Layer.ShadowOffset = CGSize.Empty;
        lamp.Layer.ShadowRadius = 5;
        lamp.Layer.ShadowOpacity = isLit ? 0.9f : 0;

        if (state != LlmConnectionState.Checking || Motion.IsReduced)
        {
            return;
        }

        var pulse = CABasicAnimation.FromKeyPath("opacity");
        pulse.From = new NSNumber(1);
        pulse.To = new NSNumber(0.25);
        pulse.Duration = 0.7;
        pulse.AutoReverses = true;
        pulse.RepeatCount = float.PositiveInfinity;
        lamp.Layer.AddAnimation(pulse, PulseKey);
    }
}
