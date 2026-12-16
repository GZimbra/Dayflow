using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Dayflow.App.Infra;
using Dayflow.Core.Domain;
using Dayflow.Core.Infra;
using Dayflow.Core.Services;
using Dayflow.Core.Sincronizacao;
using Microsoft.Extensions.Logging;

namespace Dayflow.App.ViewModels;

public sealed partial class AjustesViewModel : VmBase
{
    private readonly IConfiguracoes _cfg;
    private readonly IAgendadorLembretes _agendador;
    private readonly IExportador _exportador;
    private readonly LogArquivoProvider _logs;
    private readonly ServicoSincronizacao _sinc;
    private bool _carregando;

    public AjustesViewModel(IConfiguracoes cfg, IAgendadorLembretes agendador, IExportador exportador, LogArquivoProvider logs,
        ServicoSincronizacao sinc, IDialogos d, ILogger<AjustesViewModel> log) : base(d, log)
    {
        _sinc = sinc;
        _cfg = cfg;
        _agendador = agendador;
        _exportador = exportador;
        _logs = logs;
        Versao = $"Dayflow {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})";
    }

    public IReadOnlyList<int> Horas { get; } = Enumerable.Range(0, 24).ToList();
    public ObservableCollection<DiaOpcao> Dias { get; } = new ColecaoObservavel<DiaOpcao>();
    public string Versao { get; }

    [ObservableProperty] private bool _lembretesAtivos;
    [ObservableProperty] private int _horaInicio;
    [ObservableProperty] private int _horaFim;
    [ObservableProperty] private string _tema = "Sistema";
    [ObservableProperty] private string _statusLembretes = "";

    public IReadOnlyList<string> Temas { get; } = ["Sistema", "Claro", "Escuro"];
    public IReadOnlyList<string> Orientacoes { get; } = ["Automática (gira)", "Sempre deitado", "Sempre em pé"];
    [ObservableProperty] private string _orientacao = "Automática (gira)";

    partial void OnOrientacaoChanged(string value)
    {
        if (_carregando) return;
        var o = (OrientacaoTela)Math.Max(0, Orientacoes.ToList().IndexOf(value));
        _cfg.Orientacao = o;
        Infra.Orientacao.Aplicar(o);
    }

    public void Carregar()
    {
        _carregando = true;
        var c = _cfg.Lembretes;
        LembretesAtivos = c.Ativo;
        HoraInicio = c.HoraInicio;
        HoraFim = c.HoraFim;
        Dias.Clear();
        foreach (var (bit, sigla) in Fmt.DiasDaSemana) Dias.Add(new DiaOpcao(bit, sigla) { Marcado = (c.Dias & bit) != 0 });
        Tema = _cfg.Tema switch { AppTheme.Light => "Claro", AppTheme.Dark => "Escuro", _ => "Sistema" };
        Orientacao = Orientacoes[Math.Clamp((int)_cfg.Orientacao, 0, Orientacoes.Count - 1)];
        AtualizarStatus(c);
        _carregando = false;
    }

    partial void OnLembretesAtivosChanged(bool value) { if (!_carregando) _ = AplicarAsync(); }
    partial void OnHoraInicioChanged(int value) { if (!_carregando) _ = AplicarAsync(); }
    partial void OnHoraFimChanged(int value) { if (!_carregando) _ = AplicarAsync(); }

    partial void OnTemaChanged(string value)
    {
        if (_carregando) return;
        var t = value switch { "Claro" => AppTheme.Light, "Escuro" => AppTheme.Dark, _ => AppTheme.Unspecified };
        _cfg.Tema = t;
        if (Application.Current is { } app) app.UserAppTheme = t;
    }

    [RelayCommand]
    private Task AlternarDiaAsync(DiaOpcao? d)
    {
        if (d is null) return Task.CompletedTask;
        d.Marcado = !d.Marcado;
        return AplicarAsync();
    }

    private Task AplicarAsync() => ExecutarAsync(async () =>
    {
        var dias = Dias.Where(d => d.Marcado).Aggregate(DiasSemana.Nenhum, (a, d) => a | d.Bit);
        var nova = new ConfiguracaoLembretes(LembretesAtivos, HoraInicio, HoraFim, dias, _cfg.Lembretes.SilenciadoAte);
        if (nova.Ativo) nova.Validar();
        var permitido = await _agendador.AplicarAsync(nova);
        if (nova.Ativo && !permitido)
        {
            _carregando = true;
            LembretesAtivos = false;
            _carregando = false;
            nova = nova with { Ativo = false };
            await Dialogos.AlertaAsync("Notificações bloqueadas", "Permita notificações para o Dayflow nas configurações do Android.");
        }
        _cfg.Lembretes = nova;
        AtualizarStatus(nova);
    });

    private void AtualizarStatus(ConfiguracaoLembretes c)
    {
        if (!c.Ativo) { StatusLembretes = "Desativados"; return; }
        try
        {
            var prox = AgendaLembretes.Proximo(c, DateTime.UtcNow, TimeZoneInfo.Local);
            StatusLembretes = prox is { } p
                ? $"Próximo: {TimeZoneInfo.ConvertTimeFromUtc(p, TimeZoneInfo.Local).ToString("ddd HH:mm", Fmt.PtBr)}"
                : "Nenhum horário na janela";
        }
        catch (RegraDeNegocioException ex) { StatusLembretes = ex.Message; }
    }

    [RelayCommand]
    private Task ExportarLogAsync() => ExecutarAsync(() =>
        _exportador.CompartilharAsync($"dayflow-log-{DateTime.Now:yyyyMMdd-HHmm}.txt", _logs.Exportar(), "text/plain", "Exportar log"));

    // ===== Compartilhar histórico (celular <-> PC) =====
    // Por arquivo: o app continua sem permissão de rede. O arquivo vai pelo menu de compartilhamento
    // (Quick Share, e-mail, Drive, cabo USB) e é importado no outro aparelho, que MESCLA sem duplicar.

    [ObservableProperty] private string _statusHistorico = "";

    public string DicaHistorico =>
        DeviceInfo.Current.Platform == DevicePlatform.WinUI
            ? "Exporte aqui e importe no celular, ou importe o arquivo gerado no celular. Os dados são mesclados: nada é duplicado nem apagado sem motivo."
            : "Envie o arquivo para o PC (Quick Share, e-mail, Drive ou cabo USB) e importe no Dayflow para Windows. O caminho inverso funciona igual. Os dados são mesclados: nada é duplicado.";

    [RelayCommand]
    private Task ExportarHistoricoAsync() => ExecutarAsync(async () =>
    {
        using var mem = new MemoryStream();
        var r = await _sinc.ExportarAsync(mem, DeviceInfo.Current.Name);
        var onde = await _exportador.SalvarOuCompartilharAsync(_sinc.NomeArquivo(), mem.ToArray(), "application/json", "Compartilhar histórico do Dayflow");
        StatusHistorico = $"Exportado: {r.Tarefas} tarefa(s), {r.Projetos} projeto(s), {r.DiasDeTempo} dia(s) com tempo"
            + (onde is null ? "." : $". Salvo em {onde}");
    });

    [RelayCommand]
    private Task ImportarHistoricoAsync() => ExecutarAsync(async () =>
    {
        var tipos = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            // Android não conhece o tipo ".dayflow": qualquer arquivo; a validação é do conteúdo.
            [DevicePlatform.Android] = ["*/*"],
            [DevicePlatform.WinUI] = [ServicoSincronizacao.Extensao, ".json"],
        });
        var arq = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Escolha o histórico do Dayflow", FileTypes = tipos });
        if (arq is null) return;
        if (!await Dialogos.ConfirmarAsync("Importar histórico",
                "As tarefas, projetos, rotinas e tempos do arquivo serão mesclados com os deste aparelho. Itens iguais não são duplicados; em conflito vale a edição mais recente.",
                "Importar"))
            return;

        ResumoImportacao r;
        await using (var s = await arq.OpenReadAsync())
            r = await _sinc.ImportarAsync(s);
        WeakReferenceMessenger.Default.Send(new DadosAlterados("sincronizacao"));
        StatusHistorico = (r.Origem is { } o ? $"Importado de {o}: " : "Importado: ") + r.Texto;
        await Dialogos.AlertaAsync("Histórico importado", r.Texto);
    });
}
