using Dayflow.App.Infra;
using Dayflow.Core.Services;
using SkiaSharp;

namespace Dayflow.App.Controles;

/// <summary>
/// Relatório "apresentável" desenhado em SkiaSharp (100% local): mesmo desenho gera PNG e PDF.
/// Largura lógica fixa de 1240 px (A4 a 150 dpi); a altura cresce com o conteúdo.
/// </summary>
public static class RelatorioVisual
{
    public const int Largura = 1240;
    private const float M = 64; // margem
    private static readonly SKColor Laranja = SKColor.Parse("#FFA600");
    private static readonly SKColor LaranjaNevoa = SKColor.Parse("#FFF0D1");
    private static readonly SKColor Preto = SKColor.Parse("#17171A");
    private static readonly SKColor Cinza = SKColor.Parse("#6B6B6B");
    private static readonly SKColor CinzaClaro = SKColor.Parse("#E2DFD9");
    private static readonly SKColor Linha = SKColor.Parse("#CFCBC3");
    private static readonly SKColor Papel = SKColor.Parse("#EFEDE9");
    private static readonly SKColor Faixa = SKColor.Parse("#3A3A3D");
    private static readonly SKColor Verde = SKColor.Parse("#2E9E6A");
    private static readonly SKColor Vermelho = SKColor.Parse("#D64541");

    public static byte[] Png(Relatorio r, RelatorioEconomia? e, DateTime geradoEmLocal, Relatorio? anterior = null)
    {
        var altura = (int)Math.Ceiling(Medir(r, e, geradoEmLocal, anterior));
        using var surface = SKSurface.Create(new SKImageInfo(Largura, altura, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("Falha ao criar superfície.");
        surface.Canvas.Clear(Papel);
        Desenhar(surface.Canvas, r, e, geradoEmLocal, anterior);
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>PDF vetorial (texto selecionável), página única na largura A4.</summary>
    public static byte[] Pdf(Relatorio r, RelatorioEconomia? e, DateTime geradoEmLocal, Relatorio? anterior = null)
    {
        var altura = Medir(r, e, geradoEmLocal, anterior);
        const float escala = 595f / Largura; // pontos PDF
        using var ms = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(ms, new SKDocumentPdfMetadata
        {
            Title = "Dayflow · Relatório", Creator = "Dayflow (offline)", Producer = "Dayflow",
        }))
        {
            var c = doc.BeginPage(595, altura * escala);
            c.Scale(escala);
            c.Clear(Papel);
            Desenhar(c, r, e, geradoEmLocal, anterior);
            doc.EndPage();
            doc.Close();
        }
        return ms.ToArray();
    }

    private static float Medir(Relatorio r, RelatorioEconomia? e, DateTime g, Relatorio? ant)
    {
        using var rec = new SKPictureRecorder();
        var c = rec.BeginRecording(new SKRect(0, 0, Largura, 100_000));
        var h = Desenhar(c, r, e, g, ant);
        using var _ = rec.EndRecording();
        return h;
    }

    public static float Desenhar(SKCanvas c, Relatorio r, RelatorioEconomia? e, DateTime geradoEmLocal, Relatorio? anterior = null)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(r);
        var tf = TemaGrafico.Exportacao().Fonte;
        using var fMarca = new SKFont(tf, 20) { Embolden = true };
        using var fTitulo = new SKFont(tf, 46) { Embolden = true };
        using var fSub = new SKFont(tf, 24);
        using var fSecao = new SKFont(tf, 30) { Embolden = true };
        using var fRot = new SKFont(tf, 19);
        using var fKpi = new SKFont(tf, 52) { Embolden = true };
        using var fTxt = new SKFont(tf, 23);
        using var fTxtB = new SKFont(tf, 23) { Embolden = true };
        using var fPeq = new SKFont(tf, 19);
        using var pPreto = P(Preto); using var pBranco = P(SKColors.White); using var pCinza = P(Cinza);
        using var pLaranja = P(Laranja); using var pClaro = P(CinzaClaro); using var pNevoa = P(LaranjaNevoa);
        using var pBranco70 = P(SKColors.White.WithAlpha(180));
        using var pLinha = new SKPaint { Color = Linha, StrokeWidth = 2, IsAntialias = true };
        using var pCor = P(SKColors.Gray);

        float w = Largura, y = 0;

        // ===== Faixa do período (estilo relatório) =====
        var per = r.Periodo.Inicio == r.Periodo.Fim
            ? Cap(r.Periodo.Inicio.ToString("dddd, dd 'de' MMMM 'de' yyyy", Fmt.PtBr))
            : $"{r.Periodo.Inicio:dd/MM/yyyy} a {r.Periodo.Fim:dd/MM/yyyy} · {r.Periodo.Dias} dias";
        var comp = anterior is null ? "" : anterior.Periodo.Inicio == anterior.Periodo.Fim
            ? $"(comparando com {anterior.Periodo.Inicio:dd/MM/yyyy})"
            : $"(comparando com {anterior.Periodo.Inicio:dd/MM} a {anterior.Periodo.Fim:dd/MM/yyyy})";
        using var pFaixa = P(Faixa);
        using var fFaixa = new SKFont(tf, 22) { Embolden = true };
        using var fFaixaI = new SKFont(tf, 21) { SkewX = -0.2f };
        var rotFaixa = $"Período do relatório   |   {per}";
        var larguraFaixa = Math.Min(w - 220, M + fFaixa.MeasureText(rotFaixa) + (comp.Length > 0 ? 14 + fFaixaI.MeasureText(comp) : 0) + 70);
        using (var faixa = new SKPath())
        {
            faixa.AddRoundRect(new SKRoundRect(new SKRect(-60, 0, larguraFaixa, 76), 38, 38));
            c.DrawPath(faixa, pFaixa);
        }
        c.DrawText(rotFaixa, M, 48, SKTextAlign.Left, fFaixa, pBranco);
        if (comp.Length > 0) c.DrawText(comp, M + fFaixa.MeasureText(rotFaixa) + 14, 48, SKTextAlign.Left, fFaixaI, pBranco70);
        // Marca à direita
        c.DrawCircle(w - M - 150, 46, 20, pLaranja);
        c.DrawText("DAYFLOW", w - M - 118, 40, SKTextAlign.Left, fMarca, pPreto);
        c.DrawText("ROTINA", w - M - 118, 64, SKTextAlign.Left, fMarca, pLaranja);

        c.DrawText("Relatório de atividades", M, 160, SKTextAlign.Left, fTitulo, pPreto);
        c.DrawText($"Gerado em {geradoEmLocal:dd/MM/yyyy HH:mm} · 100% offline", M, 200, SKTextAlign.Left, fPeq, pCinza);
        y = 240;

        // ===== KPIs com régua acima/abaixo e variação =====
        var concl = r.Concluidas.Count();
        var abertas = r.EmAberto.Count();
        var canc = r.Canceladas.Count();
        var taxa = concl + abertas == 0 ? 0 : (double)concl / (concl + abertas);
        var diasComTempo = r.PorDia.Count(d => d.Minutos > 0);
        string? Var(double a, double b, bool pontos = false) =>
            anterior is null ? null : pontos ? $"({(a - b >= 0 ? "+" : "−")}{Math.Abs(a - b) * 100:0} p.p.)"
            : b <= 0 ? (a <= 0 ? "(=)" : "(novo)") : $"({(a >= b ? "+" : "−")}{Math.Abs((a - b) / b) * 100:0}%)";
        int cA = anterior?.Concluidas.Count() ?? 0, aA = anterior?.EmAberto.Count() ?? 0;
        var taxaA = cA + aA == 0 ? 0 : (double)cA / (cA + aA);
        var kpis = new (string Rot, string Val, string? Var, bool MaiorMelhor)[]
        {
            ("Tempo registrado", Fmt.Duracao(r.MinutosTotais), Var(r.MinutosTotais, anterior?.MinutosTotais ?? 0), true),
            ("Concluídas", concl.ToString(Fmt.PtBr), Var(concl, cA), true),
            ("Em aberto", abertas.ToString(Fmt.PtBr), Var(abertas, aA), false),
            ("Taxa de conclusão", taxa.ToString("P0", Fmt.PtBr).Replace(" ", "", StringComparison.Ordinal),
                concl + abertas == 0 || cA + aA == 0 ? null : Var(taxa, taxaA, pontos: true), true),
        };
        using var pRegua = new SKPaint { Color = Linha, StrokeWidth = 3, IsAntialias = true };
        using var pVar = P(Cinza);
        float gap = 36, kw = (w - 2 * M - 3 * gap) / 4, kh = 190;
        for (var i = 0; i < kpis.Length; i++)
        {
            var x = M + i * (kw + gap);
            var k = kpis[i];
            c.DrawLine(x, y, x + kw, y, pRegua);
            c.DrawText(k.Rot, x, y + 46, SKTextAlign.Left, fTxt, pPreto);
            c.DrawText(k.Val, x, y + 118, SKTextAlign.Left, fKpi, i == 0 ? pLaranja : pPreto);
            if (k.Var is { } v)
            {
                var subiu = v.StartsWith("(+", StringComparison.Ordinal) || v == "(novo)";
                var neutro = v is "(=)" || v.StartsWith("(+0", StringComparison.Ordinal) || v.StartsWith("(−0", StringComparison.Ordinal);
                pVar.Color = neutro ? Cinza : subiu == k.MaiorMelhor ? Verde : Vermelho;
                c.DrawText(v, x, y + 156, SKTextAlign.Left, fTxtB, pVar);
            }
            else if (i == 1) c.DrawText($"{canc} cancelada(s)", x, y + 156, SKTextAlign.Left, fPeq, pCinza);
            c.DrawLine(x, y + kh, x + kw, y + kh, pRegua);
        }
        y += kh + 50;
        using var fPergunta = new SKFont(tf, 34) { Embolden = true };
        c.DrawText(r.Periodo.Dias == 1 ? "Como foi o seu dia?" : "Como o seu trabalho evoluiu no período?", M, y + 10, SKTextAlign.Left, fPergunta, pPreto);
        y += 60;
        _ = diasComTempo;

        // ===== Tempo por projeto =====
        y = Secao(c, "Tempo por projeto", y, fSecao, pPreto, pLaranja);
        if (r.PorProjeto.Count == 0) { c.DrawText("Sem tempo registrado no período.", M, y + 30, SKTextAlign.Left, fTxt, pCinza); y += 60; }
        var maxProj = Math.Max(1, r.PorProjeto.Count == 0 ? 1 : r.PorProjeto.Max(p => p.Minutos));
        foreach (var p in r.PorProjeto)
        {
            pCor.Color = Cor(p.Cor);
            c.DrawCircle(M + 9, y + 22, 9, pCor);
            c.DrawText(Encurtar(p.Nome, 26), M + 30, y + 30, SKTextAlign.Left, fTxt, pPreto);
            float bx = M + 380, bw = w - M - 230 - bx;
            c.DrawRoundRect(new SKRect(bx, y + 12, bx + bw, y + 34), 11, 11, pClaro);
            c.DrawRoundRect(new SKRect(bx, y + 12, bx + Math.Max(22, bw * p.Minutos / maxProj), y + 34), 11, 11, pCor);
            c.DrawText(Fmt.Duracao(p.Minutos), w - M - 90, y + 31, SKTextAlign.Right, fTxtB, pPreto);
            c.DrawText(Pct(p.Minutos, r.MinutosTotais), w - M, y + 31, SKTextAlign.Right, fTxt, pCinza);
            y += 54;
        }
        y += 40;

        // ===== Horas por dia =====
        if (r.PorDia.Count > 1)
        {
            y = Secao(c, "Horas por dia", y, fSecao, pPreto, pLaranja);
            y = BarrasDia(c, r.PorDia, y, w, fPeq, pCinza, pPreto, pLinha) + 40;
        }

        // ===== Atividades =====
        y = Secao(c, $"Atividades ({r.Tarefas.Count})", y, fSecao, pPreto, pLaranja);
        float cProj = M + 600, cSit = M + 880, cTempo = w - M;
        c.DrawText("ATIVIDADE", M + 16, y + 26, SKTextAlign.Left, fRot, pCinza);
        c.DrawText("PROJETO", cProj, y + 26, SKTextAlign.Left, fRot, pCinza);
        c.DrawText("SITUAÇÃO", cSit, y + 26, SKTextAlign.Left, fRot, pCinza);
        c.DrawText("TEMPO", cTempo, y + 26, SKTextAlign.Right, fRot, pCinza);
        y += 42;
        c.DrawLine(M, y, w - M, y, pLinha);
        var ordem = r.Concluidas.Concat(r.EmAberto).Concat(r.Canceladas).ToList();
        if (ordem.Count == 0) { c.DrawText("Nenhuma atividade no período.", M + 16, y + 40, SKTextAlign.Left, fTxt, pCinza); y += 60; }
        for (var i = 0; i < ordem.Count; i++)
        {
            var t = ordem[i];
            if (i % 2 == 1) c.DrawRect(M, y, w - 2 * M, 56, pClaro);
            var cancel = t.Situacao == SituacaoNoPeriodo.Cancelada;
            c.DrawText(Encurtar(t.Titulo, 40), M + 16, y + 37, SKTextAlign.Left, fTxt, cancel ? pCinza : pPreto);
            c.DrawText(Encurtar(t.Projeto, 18), cProj, y + 37, SKTextAlign.Left, fTxt, pCinza);
            var (rot, fundo, texto) = t.Situacao switch
            {
                SituacaoNoPeriodo.Concluida => ("Concluída", pLaranja, pBranco),
                SituacaoNoPeriodo.Cancelada => ("Cancelada", pClaro, pCinza),
                _ => ("Em aberto", pNevoa, pPreto),
            };
            var larg = fPeq.MeasureText(rot) + 28;
            c.DrawRoundRect(new SKRect(cSit, y + 13, cSit + larg, y + 45), 16, 16, fundo);
            c.DrawText(rot, cSit + 14, y + 36, SKTextAlign.Left, fPeq, texto);
            c.DrawText(t.MinutosNoPeriodo > 0 ? Fmt.Duracao(t.MinutosNoPeriodo) : "—", cTempo - 16, y + 37, SKTextAlign.Right, fTxtB, pPreto);
            y += 56;
        }
        y += 50;

        // ===== Economia gerada =====
        if (e is { Itens.Count: > 0 })
        {
            y = Secao(c, "Economia gerada", y, fSecao, pPreto, pLaranja);
            float ew = (w - 2 * M - gap) / 2;
            c.DrawRoundRect(new SKRect(M, y, M + ew, y + 130), 18, 18, pPreto);
            c.DrawText("RECORRENTE POR MÊS", M + 24, y + 40, SKTextAlign.Left, fRot, pBranco70);
            c.DrawText(FmtEconomia(e.MinutosPorMesTotal), M + 24, y + 98, SKTextAlign.Left, fKpi, pLaranja);
            c.DrawRoundRect(new SKRect(M + ew + gap, y, w - M, y + 130), 18, 18, pClaro);
            c.DrawText("PONTUAL", M + ew + gap + 24, y + 40, SKTextAlign.Left, fRot, pCinza);
            c.DrawText(FmtEconomia(e.MinutosUnicosTotal), M + ew + gap + 24, y + 98, SKTextAlign.Left, fKpi, pPreto);
            y += 160;
            foreach (var p in e.PorProjeto)
            {
                pCor.Color = Cor(p.Cor);
                c.DrawCircle(M + 9, y + 22, 9, pCor);
                c.DrawText($"{Encurtar(p.Nome, 30)} · {p.Relatorios} tarefa(s), {p.Pessoas} pessoa(s)", M + 30, y + 30, SKTextAlign.Left, fTxt, pPreto);
                c.DrawText($"{FmtEconomia(p.MinutosPorMes)}/mês", w - M, y + 30, SKTextAlign.Right, fTxtB, pLaranja);
                y += 48;
            }
            c.DrawText("Valores informados nos relatórios de conclusão. Mês: dia útil × 21, semana × 52/12.", M, y + 24, SKTextAlign.Left, fPeq, pCinza);
            y += 70;
        }

        // ===== Rodapé =====
        c.DrawLine(M, y, w - M, y, pLinha);
        c.DrawText("Gerado localmente pelo Dayflow · 100% offline · nenhum dado foi enviado pela internet", M, y + 44, SKTextAlign.Left, fPeq, pCinza);
        return y + 80;
    }

    private static float Secao(SKCanvas c, string titulo, float y, SKFont f, SKPaint texto, SKPaint marca)
    {
        c.DrawRoundRect(new SKRect(M, y, M + 8, y + 34), 4, 4, marca);
        c.DrawText(titulo, M + 24, y + 29, SKTextAlign.Left, f, texto);
        return y + 66;
    }

    private static float BarrasDia(SKCanvas c, IReadOnlyList<MinutosDia> dias, float y, float w, SKFont f, SKPaint suave, SKPaint texto, SKPaint grade)
    {
        float altura = 240, x0 = M + 60, x1 = w - M, y0 = y + altura, y1 = y + 10;
        var maxH = Math.Max(1, (int)Math.Ceiling(dias.Max(d => d.Minutos) / 60.0));
        var passo = maxH <= 4 ? 1 : (int)Math.Ceiling(maxH / 4.0);
        var topo = (int)Math.Ceiling(maxH / (double)passo) * passo;
        for (var v = 0; v <= topo; v += passo)
        {
            var yy = y0 - (y0 - y1) * v / topo;
            c.DrawLine(x0, yy, x1, yy, grade);
            c.DrawText($"{v}h", x0 - 14, yy + 7, SKTextAlign.Right, f, suave);
        }
        var slot = (x1 - x0) / dias.Count;
        var k = Math.Max(1, (int)Math.Ceiling(70 / slot));
        var bw = Math.Min(slot * 0.62f, 48);
        using var barra = P(Laranja);
        for (var i = 0; i < dias.Count; i++)
        {
            var cx = x0 + slot * (i + 0.5f);
            var hgt = (y0 - y1) * dias[i].Minutos / 60f / topo;
            if (dias[i].Minutos > 0)
                c.DrawRoundRect(new SKRect(cx - bw / 2, y0 - hgt, cx + bw / 2, y0), 6, 6, barra);
            if (i % k == 0)
                c.DrawText(Fmt.Curto(dias[i].Dia), cx, y0 + 32, SKTextAlign.Center, f,
                    dias[i].Dia.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? suave : texto);
        }
        return y0 + 40;
    }

    private static SKPaint P(SKColor c) => new() { Color = c, IsAntialias = true };
    private static SKColor Cor(string hex) => SKColor.TryParse(hex, out var c) ? c : SKColors.Gray;
    private static string Encurtar(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
    private static string Pct(int parte, int total) => total == 0 ? "" : ((double)parte / total).ToString("P0", Fmt.PtBr).Replace(" ", "", StringComparison.Ordinal);
    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Fmt.PtBr) + s[1..];
    private static string FmtEconomia(double minutos) => Fmt.Duracao((int)Math.Round(minutos));
}
