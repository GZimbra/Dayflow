using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.OS;
using Android.Widget;
using AndroidX.Core.App;
using CommunityToolkit.Mvvm.Messaging;
using Dayflow.App.Infra;
using Dayflow.Core.Services;
using Microsoft.Extensions.Logging;

namespace Dayflow.App.Platforms.Android;

/// <summary>
/// Cronômetro fora do app: notificação contínua (visível na tela de bloqueio, com relógio nativo e Pausar)
/// com layout próprio no estilo do app, e widget de tela inicial.
/// Layout customizado torna a notificação inelegível a Live Update/Now Bar (regra do Android 16): escolha consciente.
/// Fonte da verdade continua sendo CronometroAtivo no banco; aqui só se projeta o estado.
/// </summary>
public sealed class PresencaCronometro : IRecipient<DadosAlterados>
{
    internal const string Canal = "cronometro";
    internal const int IdNotificacao = 4301;
    private const string ChaveUltima = "cronometro.ultima_tarefa";
    private readonly IServiceProvider _sp;
    private readonly ILogger<PresencaCronometro> _log;
    private readonly SemaphoreSlim _trava = new(1, 1);

    public PresencaCronometro(IServiceProvider sp, ILogger<PresencaCronometro> log)
    {
        _sp = sp;
        _log = log;
        WeakReferenceMessenger.Default.Register(this);
    }

    public void Receive(DadosAlterados message) => _ = AtualizarAsync();

    public async Task AtualizarAsync()
    {
        await _trava.WaitAsync();
        try
        {
            var ctx = global::Android.App.Application.Context;
            var estado = await _sp.GetRequiredService<ServicoCronometro>().EstadoAsync();
            var tarefas = _sp.GetRequiredService<ServicoTarefas>();
            string? titulo = null;
            int? ultima = estado?.TarefaId;
            if (estado is not null) Preferences.Default.Set(ChaveUltima, estado.TarefaId);
            else if (Preferences.Default.Get(ChaveUltima, 0) is > 0 and var u) ultima = u;
            if (ultima is not null)
            {
                try { titulo = (await tarefas.ObterAsync(ultima.Value)).Titulo; }
                catch (Exception) { Preferences.Default.Remove(ChaveUltima); ultima = null; }
            }

            if (estado is not null) await PedirPermissaoAsync(ctx);
            Notificacao(ctx, estado, titulo);
            Widget(ctx, estado, titulo, ultima is not null);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Falha ao atualizar cronômetro fora do app");
        }
        finally
        {
            _trava.Release();
        }
    }

    private bool _pediu;

    // Android 13+: sem POST_NOTIFICATIONS a notificação não aparece. Pede uma vez por sessão, só com o app aberto.
    private async Task PedirPermissaoAsync(Context ctx)
    {
        if (_pediu || !OperatingSystem.IsAndroidVersionAtLeast(33) || NotificationManagerCompat.From(ctx).AreNotificationsEnabled()) return;
        _pediu = true;
        try { await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.PostNotifications>); }
        catch (Exception ex) { _log.LogInformation(ex, "Permissão de notificação não solicitada (app fora de primeiro plano)"); }
    }

    internal static int UltimaTarefa => Preferences.Default.Get(ChaveUltima, 0);

    private static long BaseCronometro(EstadoCronometro e) =>
        SystemClock.ElapsedRealtime() - (long)e.Decorrido.TotalMilliseconds;

    private static void Notificacao(Context ctx, EstadoCronometro? e, string? titulo)
    {
        var nm = NotificationManagerCompat.From(ctx);
        if (e is null) { nm.Cancel(IdNotificacao); return; }
        if (!nm.AreNotificationsEnabled()) return;

        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            // Importância padrão (Live Update exige > MIN), sem som/vibração: só presença.
            var canal = new NotificationChannel(Canal, "Cronômetro em andamento", NotificationImportance.Default)
            {
                Description = "Atividade rodando, visível na tela de bloqueio",
                LockscreenVisibility = NotificationVisibility.Public,
            };
            canal.SetSound(null, null);
            canal.EnableVibration(false);
            ((NotificationManager)ctx.GetSystemService(Context.NotificationService)!).CreateNotificationChannel(canal);
        }

        var pkg = ctx.PackageName!;
        var res = ctx.Resources!;
        int Id(string nome, string tipo) => res.GetIdentifier(nome, tipo, pkg);
        var nome = titulo ?? "Atividade em andamento";
        var baseCron = BaseCronometro(e);
        var pausar = CronometroAcaoReceiver.Intent(ctx, CronometroAcaoReceiver.AcaoPausar);
        var inicioLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.InicioUtc, DateTimeKind.Utc), TimeZoneInfo.Local);

        // Layout próprio (estilo do app): compacta ~64dp e expandida grande (até 256dp, limite do Android).
        var compacta = new RemoteViews(pkg, Id("notif_cronometro_compacta", "layout"));
        compacta.SetTextViewText(Id("n_titulo", "id"), nome);
        compacta.SetChronometer(Id("n_tempo", "id"), baseCron, null, true);
        compacta.SetOnClickPendingIntent(Id("n_pausar", "id"), pausar);

        var grande = new RemoteViews(pkg, Id("notif_cronometro_grande", "layout"));
        grande.SetTextViewText(Id("n_titulo", "id"), nome);
        grande.SetTextViewText(Id("n_inicio", "id"), $"desde {inicioLocal:HH:mm}");
        grande.SetChronometer(Id("n_tempo", "id"), baseCron, null, true);
        grande.SetOnClickPendingIntent(Id("n_pausar", "id"), pausar);
        grande.SetOnClickPendingIntent(Id("n_abrir", "id"), AbrirApp(ctx));

        var icone = Id("ic_relogio", "drawable");
        var b = new NotificationCompat.Builder(ctx, Canal)
            .SetSmallIcon(icone != 0 ? icone : global::Android.Resource.Drawable.IcMediaPlay)
            .SetColor(unchecked((int)0xFFFFA600))
            .SetContentTitle(nome)
            .SetContentText("Cronômetro rodando no Dayflow")
            .SetStyle(new NotificationCompat.DecoratedCustomViewStyle())
            .SetCustomContentView(compacta)
            .SetCustomBigContentView(grande)
            .SetCustomHeadsUpContentView(compacta)
            .SetWhen(new DateTimeOffset(e.InicioUtc, TimeSpan.Zero).ToUnixTimeMilliseconds())
            .SetShowWhen(false)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetSilent(true)
            .SetVisibility(NotificationCompat.VisibilityPublic)
            .SetCategory(NotificationCompat.CategoryStopwatch)
            .SetPriority(NotificationCompat.PriorityHigh)
            .SetContentIntent(AbrirApp(ctx))
            // Ação padrão continua existindo para leitores de tela/relógios; o botão visual está no layout.
            .AddAction(0, "Pausar", pausar);

        nm.Notify(IdNotificacao, b.Build());
    }

    internal static PendingIntent AbrirApp(Context ctx) => PendingIntent.GetActivity(ctx, 400,
        new Intent(ctx, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop),
        PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    internal static void Widget(Context ctx, EstadoCronometro? e, string? titulo, bool temUltima)
    {
        var am = AppWidgetManager.GetInstance(ctx)!;
        var ids = am.GetAppWidgetIds(new ComponentName(ctx, Java.Lang.Class.FromType(typeof(WidgetCronometro))));
        if (ids is null || ids.Length == 0) return;

        var pkg = ctx.PackageName!;
        var res = ctx.Resources!;
        int Id(string nome, string tipo) => res.GetIdentifier(nome, tipo, pkg);
        var v = new RemoteViews(pkg, Id("widget_cronometro", "layout"));
        var rodando = e is not null;

        v.SetTextViewText(Id("w_rotulo", "id"), rodando ? "EM ANDAMENTO" : "PARADO");
        v.SetTextViewText(Id("w_titulo", "id"), titulo ?? "Nenhuma atividade ainda");
        v.SetChronometer(Id("w_tempo", "id"), rodando ? BaseCronometro(e!) : SystemClock.ElapsedRealtime(), null, rodando);
        v.SetImageViewResource(Id("w_botao", "id"), Id(rodando ? "ic_pause_preto" : "ic_play_preto", "drawable"));
        v.SetBoolean(Id("w_botao", "id"), "setEnabled", rodando || temUltima);
        v.SetOnClickPendingIntent(Id("w_botao", "id"),
            CronometroAcaoReceiver.Intent(ctx, rodando ? CronometroAcaoReceiver.AcaoPausar : CronometroAcaoReceiver.AcaoRetomar));
        v.SetOnClickPendingIntent(Id("w_raiz", "id"), AbrirApp(ctx));
        am.UpdateAppWidget(ids, v);
    }
}

/// <summary>Ações da notificação e do widget. Não exportado: só PendingIntents do próprio app chegam aqui.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class CronometroAcaoReceiver : BroadcastReceiver
{
    public const string AcaoPausar = "com.dayflow.app.CRONOMETRO_PAUSAR";
    public const string AcaoRetomar = "com.dayflow.app.CRONOMETRO_RETOMAR";

    internal static PendingIntent Intent(Context ctx, string acao) => PendingIntent.GetBroadcast(ctx,
        acao == AcaoPausar ? 411 : 412,
        new Intent(ctx, typeof(CronometroAcaoReceiver)).SetAction(acao),
        PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent?.Action is not { } acao) return;
        var pendente = GoAsync();
        _ = Task.Run(async () =>
        {
            var sp = IPlatformApplication.Current?.Services;
            try
            {
                if (sp is null) return;
                var cron = sp.GetRequiredService<ServicoCronometro>();
                if (acao == AcaoPausar) await cron.PausarAsync();
                else if (acao == AcaoRetomar && PresencaCronometro.UltimaTarefa is > 0 and var id) await cron.IniciarAsync(id);
                else return;
                // A UI e a própria presença recarregam por DadosAlterados.
                MainThread.BeginInvokeOnMainThread(() => WeakReferenceMessenger.Default.Send(new DadosAlterados("cronometro")));
            }
            catch (Exception ex)
            {
                sp?.GetService<ILogger<CronometroAcaoReceiver>>()?.LogError(ex, "Falha na ação {Acao}", acao);
                if (sp is not null) await sp.GetRequiredService<PresencaCronometro>().AtualizarAsync();
            }
            finally
            {
                pendente?.Finish();
            }
        });
    }
}

/// <summary>Widget de tela inicial (e de tela de bloqueio onde o sistema permitir widgets de terceiros).</summary>
[BroadcastReceiver(Label = "Dayflow · Cronômetro", Exported = true)]
[IntentFilter([AppWidgetManager.ActionAppwidgetUpdate])]
[MetaData(AppWidgetManager.MetaDataAppwidgetProvider, Resource = "@xml/widget_cronometro_info")]
public sealed class WidgetCronometro : AppWidgetProvider
{
    public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
    {
        if (context is null) return;
        var sp = IPlatformApplication.Current?.Services;
        if (sp is null) return;
        var pendente = GoAsync();
        _ = Task.Run(async () =>
        {
            try { await sp.GetRequiredService<PresencaCronometro>().AtualizarAsync(); }
            finally { pendente?.Finish(); }
        });
    }
}
