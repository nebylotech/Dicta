using System.Windows;
using System.Windows.Media.Effects;

namespace Dicta;

internal sealed class EdgeGlowEffect : ShaderEffect
{
    private static readonly PixelShader WaveShader = CreateShader();

    public static readonly DependencyProperty P0Property = Register("P0", 0);
    public static readonly DependencyProperty P1Property = Register("P1", 1);
    public static readonly DependencyProperty P2Property = Register("P2", 2);
    public static readonly DependencyProperty P3Property = Register("P3", 3);
    public static readonly DependencyProperty P4Property = Register("P4", 4);
    public static readonly DependencyProperty P5Property = Register("P5", 5);
    public static readonly DependencyProperty P6Property = Register("P6", 6);
    public static readonly DependencyProperty P7Property = Register("P7", 7);
    public static readonly DependencyProperty P8Property = Register("P8", 8);

    public EdgeGlowEffect()
    {
        PixelShader = WaveShader;
        UpdateAll();
    }

    public void Update(
        float time, float presence, float level, float shimmerMix, float warnMix,
        float[] bands, float tintR, float tintG, float tintB,
        double actualWidth, double actualHeight, double dpiScaleX, double dpiScaleY)
    {
        SetValue(P0Property, new Point(time, presence));
        SetValue(P1Property, new Point(level, shimmerMix));
        SetValue(P2Property, new Point(warnMix, tintB));
        SetValue(P3Property, new Point(bands[0], bands[1]));
        SetValue(P4Property, new Point(bands[2], bands[3]));
        SetValue(P5Property, new Point(bands[4], bands[5]));
        SetValue(P6Property, new Point(tintR, tintG));
        SetValue(P7Property, new Point(actualWidth, actualHeight));
        SetValue(P8Property, new Point(dpiScaleX, dpiScaleY));
        UpdateAll();
    }

    private void UpdateAll()
    {
        UpdateShaderValue(P0Property);
        UpdateShaderValue(P1Property);
        UpdateShaderValue(P2Property);
        UpdateShaderValue(P3Property);
        UpdateShaderValue(P4Property);
        UpdateShaderValue(P5Property);
        UpdateShaderValue(P6Property);
        UpdateShaderValue(P7Property);
        UpdateShaderValue(P8Property);
    }

    private static DependencyProperty Register(string name, int register) =>
        DependencyProperty.Register(
            name,
            typeof(Point),
            typeof(EdgeGlowEffect),
            new PropertyMetadata(new Point(), PixelShaderConstantCallback(register)));

    private static PixelShader CreateShader()
    {
        var shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/glow.ps", UriKind.Absolute)
        };
        shader.Freeze();
        return shader;
    }
}
