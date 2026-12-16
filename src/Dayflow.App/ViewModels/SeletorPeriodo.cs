using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dayflow.App.Infra;
using Dayflow.Core.Domain;
using Dayflow.Core.Services;

namespace Dayflow.App.ViewModels;

public enum ModoPeriodo { Dia, Semana, Mes, Personalizado }

/// <summary>Estado de período compartilhado por Relatórios e Gráficos.</summary>
public sealed partial class SeletorPeriodo : ObservableObject
{
    private readonly IRelogioCivil _relogio;

    public SeletorPeriodo(IRelogioCivil relogio, ModoPeriodo modo)
    {
        _relogio = relogio;
        Referencia = relogio.Hoje;
        Modo = modo;
        var p = Periodo.Mes(Referencia);
        Inicio = p.Inicio.ToDateTime(TimeOnly.MinValue);
        Fim = p.Fim.ToDateTime(TimeOnly.MinValue);
    }

    public event EventHandler? Mudou;

    [ObservableProperty] private ModoPeriodo _modo;
    [ObservableProperty] private DateOnly _referencia;
    [ObservableProperty] private DateTime _inicio;
    [ObservableProperty] private DateTime _fim;

    public bool EhDia => Modo == ModoPeriodo.Dia;
    public bool EhSemana => Modo == ModoPeriodo.Semana;
    public bool EhMes => Modo == ModoPeriodo.Mes;
    public bool EhPersonalizado => Modo == ModoPeriodo.Personalizado;
    public bool Navegavel => !EhPersonalizado;

    public Periodo Atual => Modo switch
    {
        ModoPeriodo.Dia => Periodo.DoDia(Referencia),
        ModoPeriodo.Semana => Periodo.Semana(Referencia),
        ModoPeriodo.Mes => Periodo.Mes(Referencia),
        _ => new Periodo(DateOnly.FromDateTime(Inicio), DateOnly.FromDateTime(Fim)),
    };

    public string Rotulo
    {
        get
        {
            try
            {
                var p = Atual;
                return Modo switch
                {
                    ModoPeriodo.Dia => $"{Fmt.DiaSemana(p.Inicio)}, {Fmt.DiaExtenso(p.Inicio)}",
                    ModoPeriodo.Mes => Fmt.MesAno(p.Inicio),
                    _ => $"{Fmt.Curto(p.Inicio)} – {Fmt.Curto(p.Fim)}/{p.Fim.Year}",
                };
            }
            catch (RegraDeNegocioException ex) { return ex.Message; }
        }
    }

    partial void OnModoChanged(ModoPeriodo value) => Notificar();
    partial void OnReferenciaChanged(DateOnly value) => Notificar();
    partial void OnInicioChanged(DateTime value) { if (EhPersonalizado && !_silencio) { Atalho = ""; Notificar(); } }
    partial void OnFimChanged(DateTime value) { if (EhPersonalizado && !_silencio) { Atalho = ""; Notificar(); } }

    [RelayCommand]
    private void DefinirModo(string? modo)
    {
        if (!Enum.TryParse<ModoPeriodo>(modo, out var m)) return;
        Atalho = "";
        if (Modo == m) Notificar(); else Modo = m;
    }

    /// <summary>Período imediatamente anterior, do mesmo tipo/tamanho (base da comparação do relatório).</summary>
    public Periodo PeriodoAnterior()
    {
        var p = Atual;
        return Modo switch
        {
            ModoPeriodo.Dia => Periodo.DoDia(p.Inicio.AddDays(-1)),
            ModoPeriodo.Semana => Periodo.Semana(p.Inicio.AddDays(-7)),
            ModoPeriodo.Mes => Periodo.Mes(p.Inicio.AddMonths(-1)),
            _ => new Periodo(p.Inicio.AddDays(-p.Dias), p.Inicio.AddDays(-1)),
        };
    }

    public string RotuloAnterior
    {
        get
        {
            try
            {
                var p = PeriodoAnterior();
                return Modo switch
                {
                    ModoPeriodo.Dia => Fmt.DiaExtenso(p.Inicio),
                    ModoPeriodo.Mes => Fmt.MesAno(p.Inicio),
                    _ => $"{Fmt.Curto(p.Inicio)} – {Fmt.Curto(p.Fim)}",
                };
            }
            catch (RegraDeNegocioException) { return "—"; }
        }
    }

    [ObservableProperty] private string _atalho = "";

    /// <summary>Atalhos de faixa de tempo: últimos N dias até hoje, ou o ano corrente até hoje ("ano").</summary>
    [RelayCommand]
    private void Ultimos(string? quantos)
    {
        var hoje = _relogio.Hoje;
        var ini = quantos == "ano" ? new DateOnly(hoje.Year, 1, 1)
            : int.TryParse(quantos, out var n) && n > 0 ? hoje.AddDays(-(n - 1)) : hoje;
        Atalho = quantos ?? "";
        _silencio = true;
        Inicio = ini.ToDateTime(TimeOnly.MinValue);
        Fim = hoje.ToDateTime(TimeOnly.MinValue);
        _silencio = false;
        if (Modo == ModoPeriodo.Personalizado) Notificar(); else Modo = ModoPeriodo.Personalizado;
    }

    private bool _silencio;
    public bool Ult7 => EhPersonalizado && Atalho == "7";
    public bool Ult30 => EhPersonalizado && Atalho == "30";
    public bool Ult90 => EhPersonalizado && Atalho == "90";
    public bool UltAno => EhPersonalizado && Atalho == "ano";

    [RelayCommand]
    private void Anterior() => Deslocar(-1);

    [RelayCommand]
    private void Seguinte() => Deslocar(1);

    [RelayCommand]
    private void Hoje() => Referencia = _relogio.Hoje;

    private void Deslocar(int s) => Referencia = Modo switch
    {
        ModoPeriodo.Dia => Referencia.AddDays(s),
        ModoPeriodo.Semana => Referencia.AddDays(7 * s),
        _ => Referencia.AddMonths(s),
    };

    private void Notificar()
    {
        foreach (var n in new[] { nameof(EhDia), nameof(EhSemana), nameof(EhMes), nameof(EhPersonalizado), nameof(Navegavel), nameof(Rotulo),
                     nameof(RotuloAnterior), nameof(Ult7), nameof(Ult30), nameof(Ult90), nameof(UltAno) })
            OnPropertyChanged(n);
        Mudou?.Invoke(this, EventArgs.Empty);
    }
}
