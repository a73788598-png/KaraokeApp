using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Platform;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Лёгкое размытие под закреплённой шапкой (как в системных приложениях): контент уходит под шапку и плавно размывается,
/// без жёсткого среза и без подложки. Своя реализация: UIVisualEffectView + градиентная маска (сверху размыто, к низу — прозрачно).
/// Вид кладётся ПОД шапку (ниже её нативных видов), касания не перехватывает.
/// </summary>
static class TopBlur
{
    const int Tag = 7731;

    public static void Attach(VisualElement first, VisualElement last)
    {
        try
        {
            if (first.Handler?.PlatformView is not UIView f || last.Handler?.PlatformView is not UIView l) return;
            var parent = f.Superview;
            if (parent == null) return;
            var blur = parent.ViewWithTag(Tag) as UIVisualEffectView;
            if (blur == null)
            {
                blur = new UIVisualEffectView(UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemUltraThinMaterialDark))
                {
                    Tag = Tag,
                    UserInteractionEnabled = false,
                    ClipsToBounds = true,
                };
                blur.Layer.Mask = new CAGradientLayer
                {
                    Colors = new[] { UIColor.Black.CGColor, UIColor.Black.CGColor, UIColor.Clear.CGColor },
                    Locations = new NSNumber[] { 0f, 0.62f, 1f },
                };
                parent.InsertSubviewBelow(blur, f);
                void Upd() { try { Layout(blur, f, l); } catch { } }
                first.SizeChanged += (s, e) => Upd();
                last.SizeChanged += (s, e) => Upd();
            }
            Layout(blur, f, l);
        }
        catch (Exception ex) { Services.Dbg.Log("шапка", "размытие: " + ex.Message); }
    }

    static void Layout(UIVisualEffectView blur, UIView first, UIView last)
    {
        var parent = blur.Superview; if (parent == null) return;
        double bottom = last.Frame.Bottom + 18, top = -300;
        double w = parent.Bounds.Width, h = bottom - top;
        if (w <= 0 || h <= 0) return;
        blur.Frame = new CGRect((nfloat)0, (nfloat)top, (nfloat)w, (nfloat)h);
        if (blur.Layer.Mask is CAGradientLayer g) g.Frame = new CGRect((nfloat)0, (nfloat)0, (nfloat)w, (nfloat)h);
        if (blur.Superview.Subviews.Length > 0) parent.InsertSubviewBelow(blur, first);
    }
}
