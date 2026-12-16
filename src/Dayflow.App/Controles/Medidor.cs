using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace Dayflow.App.Controles;

/// <summary>
/// Medidor (gauge) em arco de 240°: trilho neutro, arco laranja com ponta arredondada e marcador na ponta.
/// O número fica em Labels sobrepostos no XAML (fonte e tema do app); aqui só o desenho.
/// </summary>
public sealed class Medidor : SKCanvasView
{
    public static readonly BindableProperty ValorProperty = BindableProperty.Create(
        nameof(Valor), typeof(double), typeof(Medidor), 0d,
        propertyChanged: (b, _, _) => ((Medidor)b).InvalidateSurface());

    public static readonly BindableProperty EspessuraProperty = BindableProperty.Create(
        nameof(Espessura), typeof(double), typeof(Medidor), 12d,
        propertyChanged: (b, _, _) => ((Medidor)b).InvalidateSurface());

    /// <summary>0..1 (valores fora são limitados).</summary>
    public double Valor
    {
        get => (double)GetValue(ValorProperty);
        set => SetValue(ValorProperty, value);
    }

    /// <summary>Espessura do arco em dp.</summary>
    public double Espessura
    {
        get => (double)GetValue(EspessuraProperty);
        set => SetValue(EspessuraProperty, value);
    }

    private const float Inicio = 150f;
    private const float Varredura = 240f;
    private static readonly SKColor Laranja = SKColor.Parse("#FFA600");
    private static readonly SKColor LaranjaClaro = SKColor.Parse("#FFC94D");

    public Medidor()
    {
        IgnorePixelScaling = false;
        BackgroundColor = Colors.Transparent;
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var c = e.Surface.Canvas;
        c.Clear(SKColors.Transparent);
        DesenhoSeguro.Executar(c, e.Info, () => Desenhar(c, e.Info.Width, e.Info.Height, e.Info.Width / (float)Math.Max(1, Width)), nameof(Medidor));
    }

    private void Desenhar(SKCanvas c, int w, int h, float escala)
    {
        var escuro = Application.Current?.RequestedTheme == AppTheme.Dark;
        var esp = (float)Espessura * escala;
        var lado = Math.Min(w, h * 1.18f);
        var r = lado / 2f - esp;
        var cx = w / 2f;
        var cy = r + esp + 2 * escala;
        var ret = new SKRect(cx - r, cy - r, cx + r, cy + r);
        var v = (float)Math.Clamp(double.IsNaN(Valor) ? 0 : Valor, 0, 1);

        using var trilho = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = esp, StrokeCap = SKStrokeCap.Round, IsAntialias = true,
            Color = escuro ? SKColor.Parse("#2E2E33") : SKColor.Parse("#EDE9E1"),
        };
        using (var p = new SKPath())
        {
            p.AddArc(ret, Inicio, Varredura);
            c.DrawPath(p, trilho);
        }

        // Marcas finas a cada 10% (estilo instrumento).
        using var marca = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f * escala, IsAntialias = true,
            Color = escuro ? SKColor.Parse("#4A4A50") : SKColor.Parse("#CFC9BE"),
        };
        for (var i = 0; i <= 10; i++)
        {
            var a = (Inicio + Varredura * i / 10f) * MathF.PI / 180f;
            float r0 = r - esp * 0.9f - 3 * escala, r1 = r0 - (i % 5 == 0 ? 7 : 4) * escala;
            c.DrawLine(cx + r0 * MathF.Cos(a), cy + r0 * MathF.Sin(a), cx + r1 * MathF.Cos(a), cy + r1 * MathF.Sin(a), marca);
        }

        if (v <= 0) return;
        using var arco = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = esp, StrokeCap = SKStrokeCap.Round, IsAntialias = true,
            Shader = SKShader.CreateSweepGradient(new SKPoint(cx, cy), [LaranjaClaro, Laranja, Laranja], [0f, 0.5f, 1f],
                SKShaderTileMode.Clamp, Inicio - 10, Inicio + Varredura),
        };
        using (var p = new SKPath())
        {
            p.AddArc(ret, Inicio, Math.Max(0.5f, Varredura * v));
            c.DrawPath(p, arco);
        }

        // Marcador na ponta do arco.
        var fim = (Inicio + Varredura * v) * MathF.PI / 180f;
        var px = cx + r * MathF.Cos(fim);
        var py = cy + r * MathF.Sin(fim);
        using var anel = new SKPaint { IsAntialias = true, Color = escuro ? SKColor.Parse("#1A1A1D") : SKColors.White };
        using var miolo = new SKPaint { IsAntialias = true, Color = Laranja };
        c.DrawCircle(px, py, esp * 0.78f, anel);
        c.DrawCircle(px, py, esp * 0.42f, miolo);
    }
}
