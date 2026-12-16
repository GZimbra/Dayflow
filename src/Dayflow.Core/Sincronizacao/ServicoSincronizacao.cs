using System.Text.Json;
using Dayflow.Core.Data;
using Dayflow.Core.Domain;
using Microsoft.Extensions.Logging;
using SQLite;

namespace Dayflow.Core.Sincronizacao;

/// <summary>
/// Compartilha o histórico entre aparelhos por arquivo (sem rede: o app continua sem permissão INTERNET).
/// Exportar gera um retrato completo; importar MESCLA no banco local, numa única transação:
///  - entidades casam por Uid; sem Uid conhecido, projeto casa por nome e instância de rotina por (rotina, dia).
///    Nesses casos os dois aparelhos convergem para o menor Uid (determinístico, sem duplicar).
///  - conflito de edição: vence o AtualizadoEm mais recente (last-writer-wins).
///  - exclusão viaja como lápide e só apaga o que não foi editado depois dela.
///  - tempo: fatias por aparelho (SincRegistro), cada uma LWW; RegistroDiario = soma das fatias.
///    Importar o mesmo arquivo N vezes dá o mesmo resultado (idempotente).
/// </summary>
public sealed class ServicoSincronizacao(BancoDayflow banco, IRelogioCivil relogio, ILogger<ServicoSincronizacao> log)
{
    public const long TamanhoMaximo = 64L * 1024 * 1024;
    public const string Extensao = ".dayflow";
    private const int SegundosDia = 86_400;
    private const int ObservacaoMax = RegistroDiario.ObservacaoMax;

    public Task<string> DispositivoAsync(CancellationToken ct = default) => banco.LerAsync(Dispositivo, ct);

    public string NomeArquivo() =>
        $"dayflow-historico-{TimeZoneInfo.ConvertTimeFromUtc(relogio.AgoraUtc, relogio.Fuso):yyyyMMdd-HHmm}{Extensao}";

    public async Task<ResumoExportacao> ExportarAsync(Stream destino, string? nomeDispositivo, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destino);
        // Escrita: consolida a fatia de tempo deste aparelho antes de montar o retrato.
        var pacote = await banco.EscreverAsync(c =>
        {
            ConsolidarTempoLocal(c);
            return Montar(c, nomeDispositivo);
        }, ct).ConfigureAwait(false);

        var inicio = destino.CanSeek ? destino.Position : 0;
        await JsonSerializer.SerializeAsync(destino, pacote, ContextoJsonSinc.Default.PacoteHistorico, ct).ConfigureAwait(false);
        await destino.FlushAsync(ct).ConfigureAwait(false);
        var bytes = destino.CanSeek ? destino.Position - inicio : 0;
        log.LogInformation("Histórico exportado: {Tarefas} tarefas, {Tempos} fatias", pacote.Tarefas.Count, pacote.Tempos.Count);
        return new ResumoExportacao(pacote.Projetos.Count, pacote.Tarefas.Count,
            pacote.Tempos.Select(t => (t.TarefaUid, t.Data)).Distinct().Count(), bytes);
    }

    public async Task<ResumoImportacao> ImportarAsync(Stream origem, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(origem);
        var pacote = await Ler(origem, ct).ConfigureAwait(false);
        var r = await banco.EscreverAsync(c => Mesclar(c, pacote), ct).ConfigureAwait(false);
        log.LogInformation("Histórico importado: {Novos} novos, {Atualizados} atualizados, {Excluidos} excluídos, {Ignorados} ignorados",
            r.Novos, r.Atualizados, r.Excluidos, r.Ignorados);
        return r;
    }

    // ───────────────────────── leitura do arquivo ─────────────────────────

    private static async Task<PacoteHistorico> Ler(Stream origem, CancellationToken ct)
    {
        if (origem.CanSeek && origem.Length - origem.Position > TamanhoMaximo)
            throw new RegraDeNegocioException("sinc.grande", "Arquivo grande demais para um histórico do Dayflow.");
        // Cópia limitada: stream de content provider (Android) não informa tamanho.
        using var mem = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await origem.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            if (mem.Length + n > TamanhoMaximo)
                throw new RegraDeNegocioException("sinc.grande", "Arquivo grande demais para um histórico do Dayflow.");
            mem.Write(buf, 0, n);
        }
        mem.Position = 0;

        PacoteHistorico? p;
        try { p = JsonSerializer.Deserialize(mem, ContextoJsonSinc.Default.PacoteHistorico); }
        catch (JsonException) { p = null; }
        if (p is null || p.Formato != PacoteHistorico.FormatoEsperado || string.IsNullOrWhiteSpace(p.Dispositivo))
            throw new RegraDeNegocioException("sinc.invalido", "O arquivo não é um histórico do Dayflow.");
        if (p.Versao > PacoteHistorico.VersaoAtual)
            throw new RegraDeNegocioException("sinc.versao", "Histórico gerado por uma versão mais nova do Dayflow. Atualize este aparelho.");
        return p;
    }

    // ───────────────────────── exportação ─────────────────────────

    internal PacoteHistorico Montar(SQLiteConnection c, string? nomeDispositivo) => new()
    {
        Dispositivo = Dispositivo(c),
        NomeDispositivo = string.IsNullOrWhiteSpace(nomeDispositivo) ? null : nomeDispositivo.Trim(),
        GeradoEm = Mapeamento.Utc(relogio.AgoraUtc),
        Projetos = c.Query<ProjetoSinc>("SELECT Uid, Nome, Cor, Ativo, AtualizadoEm FROM Projeto ORDER BY Id"),
        Rotinas = c.Query<RotinaSinc>("""
            SELECT r.Uid, r.Titulo, r.Descricao, p.Uid AS ProjetoUid, r.DiasSemana, r.Ativa, r.DataInicio, r.CriadoEm, r.AtualizadoEm
            FROM Rotina r LEFT JOIN Projeto p ON p.Id = r.ProjetoId ORDER BY r.Id
            """),
        Tarefas = c.Query<TarefaSinc>("""
            SELECT t.Uid, p.Uid AS ProjetoUid, r.Uid AS RotinaUid, t.Titulo, t.Descricao, t.DataInicio, t.DataFimPrevista,
                   t.Status, t.DataConclusao, t.CriadoEm, t.AtualizadoEm
            FROM Tarefa t LEFT JOIN Projeto p ON p.Id = t.ProjetoId LEFT JOIN Rotina r ON r.Id = t.RotinaId ORDER BY t.Id
            """),
        Tempos = c.Query<TempoSinc>("""
            SELECT t.Uid AS TarefaUid, s.Data, s.Dispositivo, s.Segundos, s.AtualizadoEm
            FROM SincRegistro s JOIN Tarefa t ON t.Id = s.TarefaId ORDER BY s.Data, t.Id
            """),
        Observacoes = c.Query<ObservacaoSinc>("""
            SELECT t.Uid AS TarefaUid, g.Data, g.Observacao
            FROM RegistroDiario g JOIN Tarefa t ON t.Id = g.TarefaId WHERE g.Observacao IS NOT NULL
            """),
        Sessoes = c.Query<SessaoSinc>("""
            SELECT t.Uid AS TarefaUid, s.Data, s.InicioMin, s.FimMin
            FROM SessaoTempo s JOIN Tarefa t ON t.Id = s.TarefaId ORDER BY s.Data, s.InicioMin
            """),
        Horarios = c.Query<HorarioSinc>("""
            SELECT t.Uid AS TarefaUid, h.Data, h.InicioMin, h.DuracaoMin FROM HorarioDia h JOIN Tarefa t ON t.Id = h.TarefaId
            """),
        Ordens = c.Query<OrdemSinc>("""
            SELECT t.Uid AS TarefaUid, o.Data, o.Posicao FROM OrdemDia o JOIN Tarefa t ON t.Id = o.TarefaId
            """),
        Relatorios = c.Query<RelatorioSinc>("""
            SELECT t.Uid AS TarefaUid, r.Resumo, r.Beneficiados, r.MinutosEconomizados, r.Frequencia, r.Pessoas, r.CriadoEm, r.AtualizadoEm
            FROM RelatorioConclusao r JOIN Tarefa t ON t.Id = r.TarefaId
            """),
        Exclusoes = c.Query<ExclusaoSinc>("SELECT Uid, Tipo, ExcluidoEm FROM SincExclusao"),
    };

    internal static string Dispositivo(SQLiteConnection c) =>
        c.ExecuteScalar<string>("SELECT Valor FROM SincConfig WHERE Chave = 'dispositivo'")
        ?? throw new InvalidOperationException("SincConfig sem dispositivo.");

    /// <summary>
    /// Faz SincRegistro (fatias) bater com RegistroDiario (verdade local), atribuindo a diferença:
    /// tempo novo vai para a fatia deste aparelho; tempo removido sai primeiro da fatia deste aparelho,
    /// depois das maiores fatias dos outros (a redução viaja com carimbo novo).
    /// </summary>
    internal void ConsolidarTempoLocal(SQLiteConnection c)
    {
        var eu = Dispositivo(c);
        var agora = Mapeamento.Utc(relogio.AgoraUtc);
        var totais = c.Query<TotalLinha>("SELECT TarefaId, Data, TempoGastoMin * 60 + SegundosResiduais AS Segundos FROM RegistroDiario")
            .ToDictionary(t => (t.TarefaId, t.Data), t => t.Segundos);
        var fatias = c.Query<FatiaLinha>("SELECT TarefaId, Data, Dispositivo, Segundos, AtualizadoEm FROM SincRegistro")
            .GroupBy(f => (f.TarefaId, f.Data))
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var chave in totais.Keys.Union(fatias.Keys).ToList())
        {
            var total = totais.GetValueOrDefault(chave);
            var lista = fatias.GetValueOrDefault(chave) ?? [];
            var diff = total - lista.Sum(f => f.Segundos);
            if (diff == 0) continue;

            if (diff > 0)
            {
                var minha = lista.Find(f => f.Dispositivo == eu);
                GravarFatia(c, chave.TarefaId, chave.Data, eu, (minha?.Segundos ?? 0) + diff, Carimbo(agora, minha));
                continue;
            }

            var falta = -diff;
            foreach (var f in lista.OrderBy(f => f.Dispositivo == eu ? 0 : 1).ThenByDescending(f => f.Segundos))
            {
                if (falta == 0) break;
                var tira = Math.Min(falta, f.Segundos);
                if (tira == 0) continue;
                GravarFatia(c, chave.TarefaId, chave.Data, f.Dispositivo, f.Segundos - tira, Carimbo(agora, f));
                falta -= tira;
            }
        }
    }

    /// <summary>Carimbo estritamente crescente por fatia (relógio igual ou atrasado não pode empatar com a versão anterior).</summary>
    private static long Carimbo(long agora, FatiaLinha? anterior) => anterior is null ? agora : Math.Max(agora, anterior.AtualizadoEm + 1);

    private static void GravarFatia(SQLiteConnection c, int tarefaId, int data, string disp, int segundos, long em) =>
        c.Execute("""
            INSERT INTO SincRegistro (TarefaId, Data, Dispositivo, Segundos, AtualizadoEm) VALUES (?1, ?2, ?3, ?4, ?5)
            ON CONFLICT (TarefaId, Data, Dispositivo) DO UPDATE SET Segundos = excluded.Segundos, AtualizadoEm = excluded.AtualizadoEm
            """, tarefaId, data, disp, Math.Clamp(segundos, 0, SegundosDia), em);

    // ───────────────────────── importação ─────────────────────────

    internal ResumoImportacao Mesclar(SQLiteConnection c, PacoteHistorico p)
    {
        if (p.Dispositivo == Dispositivo(c))
            throw new RegraDeNegocioException("sinc.mesmo_aparelho", "Este arquivo foi gerado neste mesmo aparelho.");

        ConsolidarTempoLocal(c);
        var m = new Contadores();

        AplicarExclusoes(c, p.Exclusoes, m);
        var lapides = c.Query<ExclusaoSinc>("SELECT Uid, Tipo, ExcluidoEm FROM SincExclusao")
            .ToDictionary(e => e.Uid, e => e.ExcluidoEm, StringComparer.Ordinal);
        bool Enterrado(string uid, long atualizadoEm) => lapides.TryGetValue(uid, out var em) && em >= atualizadoEm;

        var projetos = MesclarProjetos(c, p.Projetos, Enterrado, m);
        var rotinas = MesclarRotinas(c, p.Rotinas, projetos, Enterrado, m);
        var (tarefas, venceram) = MesclarTarefas(c, p.Tarefas, projetos, rotinas, Enterrado, m);

        MesclarTempos(c, p, tarefas, m);
        MesclarSessoes(c, p.Sessoes, tarefas, m);
        MesclarHorarios(c, p.Horarios, tarefas, venceram, m);
        MesclarOrdens(c, p.Ordens, tarefas, m);
        MesclarRelatorios(c, p.Relatorios, tarefas, m);

        return new ResumoImportacao(p.NomeDispositivo, m.Novos, m.Atualizados, m.Excluidos, m.Dias, m.Ignorados);
    }

    private static void AplicarExclusoes(SQLiteConnection c, List<ExclusaoSinc> exclusoes, Contadores m)
    {
        // Ordem: tarefas, rotinas, projetos (rotina com instâncias não pode sair antes delas).
        foreach (var e in exclusoes.Where(e => e.Tipo is >= 1 and <= 3 && !string.IsNullOrEmpty(e.Uid)).OrderByDescending(e => e.Tipo))
        {
            c.Execute("""
                INSERT INTO SincExclusao (Uid, Tipo, ExcluidoEm) VALUES (?1, ?2, ?3)
                ON CONFLICT (Uid) DO UPDATE SET ExcluidoEm = MAX(ExcluidoEm, excluded.ExcluidoEm)
                """, e.Uid, e.Tipo, e.ExcluidoEm);

            var (tabela, carimbo) = e.Tipo switch
            {
                1 => ("Projeto", "AtualizadoEm"),
                2 => ("Rotina", "AtualizadoEm"),
                _ => ("Tarefa", "AtualizadoEm"),
            };
            // Só apaga se não houve edição local depois da exclusão remota. Tabela/coluna são constantes.
            var id = c.ExecuteScalar<int?>($"SELECT Id FROM {tabela} WHERE Uid = ?1 AND {carimbo} <= ?2", e.Uid, e.ExcluidoEm);
            if (id is null) continue;
            try
            {
                c.Execute($"DELETE FROM {tabela} WHERE Id = ?1", id);
                m.Excluidos++;
            }
            catch (SQLiteException) { m.Ignorados++; } // ex.: rotina ainda com instâncias locais
            // A trigger regravou a lápide com "agora": mantém o carimbo original para não "vencer" edições futuras.
            c.Execute("UPDATE SincExclusao SET ExcluidoEm = ?2 WHERE Uid = ?1", e.Uid, e.ExcluidoEm);
        }
    }

    private static Dictionary<string, int> MesclarProjetos(SQLiteConnection c, List<ProjetoSinc> remotos,
        Func<string, long, bool> enterrado, Contadores m)
    {
        var mapa = c.Query<IdUid>("SELECT Id, Uid FROM Projeto").ToDictionary(x => x.Uid, x => x.Id, StringComparer.Ordinal);
        foreach (var rp in remotos)
        {
            if (string.IsNullOrEmpty(rp.Uid) || enterrado(rp.Uid, rp.AtualizadoEm)) continue;
            var local = c.Query<ProjetoLocal>("SELECT Id, Uid, AtualizadoEm FROM Projeto WHERE Uid = ?1", rp.Uid).FirstOrDefault()
                     ?? c.Query<ProjetoLocal>("SELECT Id, Uid, AtualizadoEm FROM Projeto WHERE Nome = ?1 COLLATE NOCASE", rp.Nome.Trim()).FirstOrDefault();
            try
            {
                if (local is null)
                {
                    c.Execute("INSERT INTO Projeto (Nome, Cor, Ativo, Uid, AtualizadoEm) VALUES (?1, ?2, ?3, ?4, ?5)",
                        rp.Nome.Trim(), rp.Cor, rp.Ativo, rp.Uid, Math.Max(1, rp.AtualizadoEm));
                    mapa[rp.Uid] = (int)c.ExecuteScalar<long>("SELECT last_insert_rowid()");
                    m.Novos++;
                    continue;
                }
                UnificarUid(c, "Projeto", local.Id, local.Uid, rp.Uid, mapa);
                if (rp.AtualizadoEm > local.AtualizadoEm)
                {
                    c.Execute("UPDATE Projeto SET Nome = ?2, Cor = ?3, Ativo = ?4, AtualizadoEm = ?5 WHERE Id = ?1",
                        local.Id, rp.Nome.Trim(), rp.Cor, rp.Ativo, rp.AtualizadoEm);
                    m.Atualizados++;
                }
            }
            catch (SQLiteException) { m.Ignorados++; } // nome já usado por outro projeto, cor inválida...
        }
        return mapa;
    }

    private static Dictionary<string, int> MesclarRotinas(SQLiteConnection c, List<RotinaSinc> remotas,
        Dictionary<string, int> projetos, Func<string, long, bool> enterrado, Contadores m)
    {
        var mapa = c.Query<IdUid>("SELECT Id, Uid FROM Rotina").ToDictionary(x => x.Uid, x => x.Id, StringComparer.Ordinal);
        foreach (var rr in remotas)
        {
            if (string.IsNullOrEmpty(rr.Uid) || enterrado(rr.Uid, rr.AtualizadoEm)) continue;
            int? projetoId = rr.ProjetoUid is { } pu && projetos.TryGetValue(pu, out var pid) ? pid : null;
            var local = c.Query<CarimboLocal>("SELECT Id, AtualizadoEm FROM Rotina WHERE Uid = ?1", rr.Uid).FirstOrDefault();
            try
            {
                if (local is null)
                {
                    c.Execute("""
                        INSERT INTO Rotina (Titulo, Descricao, ProjetoId, DiasSemana, Ativa, DataInicio, CriadoEm, AtualizadoEm, Uid)
                        VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)
                        """, rr.Titulo, rr.Descricao, projetoId, rr.DiasSemana, rr.Ativa, rr.DataInicio, rr.CriadoEm, rr.AtualizadoEm, rr.Uid);
                    mapa[rr.Uid] = (int)c.ExecuteScalar<long>("SELECT last_insert_rowid()");
                    m.Novos++;
                }
                else if (rr.AtualizadoEm > local.AtualizadoEm)
                {
                    c.Execute("""
                        UPDATE Rotina SET Titulo = ?2, Descricao = ?3, ProjetoId = ?4, DiasSemana = ?5, Ativa = ?6, DataInicio = ?7, AtualizadoEm = ?8
                        WHERE Id = ?1
                        """, local.Id, rr.Titulo, rr.Descricao, projetoId, rr.DiasSemana, rr.Ativa, rr.DataInicio, rr.AtualizadoEm);
                    m.Atualizados++;
                }
            }
            catch (SQLiteException) { m.Ignorados++; }
        }
        return mapa;
    }

    private static (Dictionary<string, int> Mapa, HashSet<int> Venceram) MesclarTarefas(SQLiteConnection c, List<TarefaSinc> remotas,
        Dictionary<string, int> projetos, Dictionary<string, int> rotinas, Func<string, long, bool> enterrado, Contadores m)
    {
        var mapa = c.Query<IdUid>("SELECT Id, Uid FROM Tarefa").ToDictionary(x => x.Uid, x => x.Id, StringComparer.Ordinal);
        var venceram = new HashSet<int>();
        foreach (var rt in remotas)
        {
            if (string.IsNullOrEmpty(rt.Uid) || enterrado(rt.Uid, rt.AtualizadoEm)) continue;
            int? projetoId = rt.ProjetoUid is { } pu && projetos.TryGetValue(pu, out var pid) ? pid : null;
            int? rotinaId = rt.RotinaUid is { } ru && rotinas.TryGetValue(ru, out var rid) ? rid : null;
            // Instância de rotina sem vínculo de rotina local vira avulsa: CHECK exige DataFimPrevista = DataInicio só com rotina.

            var local = c.Query<TarefaLocal>("SELECT Id, Uid, AtualizadoEm FROM Tarefa WHERE Uid = ?1", rt.Uid).FirstOrDefault();
            if (local is null && rotinaId is not null)
            {
                // Mesma rotina materializada nos dois aparelhos no mesmo dia: é a mesma tarefa.
                local = c.Query<TarefaLocal>("SELECT Id, Uid, AtualizadoEm FROM Tarefa WHERE RotinaId = ?1 AND DataInicio = ?2",
                    rotinaId, rt.DataInicio).FirstOrDefault();
            }
            try
            {
                if (local is null)
                {
                    c.Execute("""
                        INSERT INTO Tarefa (ProjetoId, RotinaId, Titulo, Descricao, DataInicio, DataFimPrevista, Status, DataConclusao,
                                            CriadoEm, AtualizadoEm, Uid)
                        VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11)
                        """, projetoId, rotinaId, rt.Titulo, rt.Descricao, rt.DataInicio, rt.DataFimPrevista, rt.Status, rt.DataConclusao,
                        rt.CriadoEm, rt.AtualizadoEm, rt.Uid);
                    var id = (int)c.ExecuteScalar<long>("SELECT last_insert_rowid()");
                    mapa[rt.Uid] = id;
                    venceram.Add(id);
                    m.Novos++;
                    continue;
                }
                UnificarUid(c, "Tarefa", local.Id, local.Uid, rt.Uid, mapa);
                if (rt.AtualizadoEm > local.AtualizadoEm)
                {
                    c.Execute("""
                        UPDATE Tarefa SET ProjetoId = ?2, RotinaId = ?3, Titulo = ?4, Descricao = ?5, DataInicio = ?6, DataFimPrevista = ?7,
                                          Status = ?8, DataConclusao = ?9, CriadoEm = MIN(CriadoEm, ?10), AtualizadoEm = ?11
                        WHERE Id = ?1
                        """, local.Id, projetoId, rotinaId, rt.Titulo, rt.Descricao, rt.DataInicio, rt.DataFimPrevista, rt.Status,
                        rt.DataConclusao, rt.CriadoEm, rt.AtualizadoEm);
                    venceram.Add(local.Id);
                    m.Atualizados++;
                }
            }
            catch (SQLiteException) { m.Ignorados++; }
        }
        return (mapa, venceram);
    }

    /// <summary>Mesmo item criado nos dois aparelhos: ambos ficam com o menor Uid.</summary>
    private static void UnificarUid(SQLiteConnection c, string tabela, int id, string uidLocal, string uidRemoto, Dictionary<string, int> mapa)
    {
        mapa[uidRemoto] = id;
        if (uidLocal == uidRemoto || string.CompareOrdinal(uidLocal, uidRemoto) < 0) return;
        c.Execute($"UPDATE {tabela} SET Uid = ?2 WHERE Id = ?1", id, uidRemoto);
        mapa.Remove(uidLocal);
    }

    private static void MesclarTempos(SQLiteConnection c, PacoteHistorico p, Dictionary<string, int> tarefas, Contadores m)
    {
        var locais = c.Query<FatiaLinha>("SELECT TarefaId, Data, Dispositivo, Segundos, AtualizadoEm FROM SincRegistro")
            .ToDictionary(f => (f.TarefaId, f.Data, f.Dispositivo));
        var afetados = new HashSet<(int TarefaId, int Data)>();

        foreach (var t in p.Tempos)
        {
            if (!tarefas.TryGetValue(t.TarefaUid, out var tid) || string.IsNullOrEmpty(t.Dispositivo)) continue;
            if (t.Segundos is < 0 or > SegundosDia) { m.Ignorados++; continue; }
            // Empate de carimbo: vale a versão de quem é dono da fatia.
            if (locais.TryGetValue((tid, t.Data, t.Dispositivo), out var atual)
                && (atual.AtualizadoEm > t.AtualizadoEm || (atual.AtualizadoEm == t.AtualizadoEm && t.Dispositivo != p.Dispositivo))) continue;
            if (atual is not null && atual.Segundos == t.Segundos && atual.AtualizadoEm == t.AtualizadoEm) continue;
            GravarFatia(c, tid, t.Data, t.Dispositivo, t.Segundos, t.AtualizadoEm);
            afetados.Add((tid, t.Data));
        }

        foreach (var (tid, data) in afetados)
        {
            var soma = Math.Min(SegundosDia, c.ExecuteScalar<long>("SELECT COALESCE(SUM(Segundos), 0) FROM SincRegistro WHERE TarefaId = ?1 AND Data = ?2", tid, data));
            var obs = c.ExecuteScalar<string?>("SELECT Observacao FROM RegistroDiario WHERE TarefaId = ?1 AND Data = ?2", tid, data);
            if (soma == 0 && obs is null)
                c.Execute("DELETE FROM RegistroDiario WHERE TarefaId = ?1 AND Data = ?2", tid, data);
            else
                GravarRegistro(c, tid, data, soma, obs);
        }
        m.Dias += afetados.Count;

        foreach (var o in p.Observacoes)
        {
            if (string.IsNullOrWhiteSpace(o.Observacao) || !tarefas.TryGetValue(o.TarefaUid, out var tid)) continue;
            var remota = o.Observacao.Trim();
            var linha = c.Query<RegistroLocal>("SELECT TempoGastoMin * 60 + SegundosResiduais AS Segundos, Observacao FROM RegistroDiario WHERE TarefaId = ?1 AND Data = ?2",
                tid, o.Data).FirstOrDefault();
            var atual = linha?.Observacao;
            if (atual is not null && atual.Contains(remota, StringComparison.Ordinal)) continue;
            var nova = atual is null || remota.Contains(atual, StringComparison.Ordinal) ? remota : $"{atual} | {remota}";
            if (nova.Length > ObservacaoMax) nova = nova[..ObservacaoMax];
            GravarRegistro(c, tid, o.Data, linha?.Segundos ?? 0, nova);
        }
    }

    private static void GravarRegistro(SQLiteConnection c, int tarefaId, int data, long segundos, string? obs) =>
        c.Execute("""
            INSERT INTO RegistroDiario (TarefaId, Data, TempoGastoMin, SegundosResiduais, Observacao) VALUES (?1, ?2, ?3, ?4, ?5)
            ON CONFLICT (Data, TarefaId) DO UPDATE SET
                TempoGastoMin = excluded.TempoGastoMin, SegundosResiduais = excluded.SegundosResiduais, Observacao = excluded.Observacao
            """, tarefaId, data, (int)(segundos / 60), (int)(segundos % 60), obs);

    private static void MesclarSessoes(SQLiteConnection c, List<SessaoSinc> sessoes, Dictionary<string, int> tarefas, Contadores m)
    {
        foreach (var s in sessoes)
        {
            if (!tarefas.TryGetValue(s.TarefaUid, out var tid)) continue;
            try
            {
                c.Execute("""
                    INSERT INTO SessaoTempo (TarefaId, Data, InicioMin, FimMin)
                    SELECT ?1, ?2, ?3, ?4
                    WHERE NOT EXISTS (SELECT 1 FROM SessaoTempo WHERE TarefaId = ?1 AND Data = ?2 AND InicioMin = ?3 AND FimMin = ?4)
                    """, tid, s.Data, s.InicioMin, s.FimMin);
            }
            catch (SQLiteException) { m.Ignorados++; }
        }
    }

    private static void MesclarHorarios(SQLiteConnection c, List<HorarioSinc> horarios, Dictionary<string, int> tarefas,
        HashSet<int> venceram, Contadores m)
    {
        var porTarefa = horarios.Where(h => tarefas.ContainsKey(h.TarefaUid)).GroupBy(h => tarefas[h.TarefaUid]);
        foreach (var g in porTarefa)
        {
            // Tarefa remota mais nova: o planejamento remoto substitui o local; senão só completa dias vazios.
            if (venceram.Contains(g.Key)) c.Execute("DELETE FROM HorarioDia WHERE TarefaId = ?1", g.Key);
            foreach (var h in g)
            {
                try
                {
                    c.Execute("INSERT OR IGNORE INTO HorarioDia (TarefaId, Data, InicioMin, DuracaoMin) VALUES (?1, ?2, ?3, ?4)",
                        g.Key, h.Data, h.InicioMin, h.DuracaoMin);
                }
                catch (SQLiteException) { m.Ignorados++; }
            }
        }
    }

    private static void MesclarOrdens(SQLiteConnection c, List<OrdemSinc> ordens, Dictionary<string, int> tarefas, Contadores m)
    {
        // A ordem é por dia: só adota a ordem remota em dias que ainda não foram ordenados aqui.
        var diasOrdenados = c.QueryScalars<int>("SELECT DISTINCT Data FROM OrdemDia").ToHashSet();
        foreach (var o in ordens.Where(o => !diasOrdenados.Contains(o.Data) && tarefas.ContainsKey(o.TarefaUid)))
        {
            try
            {
                c.Execute("INSERT OR IGNORE INTO OrdemDia (Data, TarefaId, Posicao) VALUES (?1, ?2, ?3)", o.Data, tarefas[o.TarefaUid], o.Posicao);
            }
            catch (SQLiteException) { m.Ignorados++; }
        }
    }

    private static void MesclarRelatorios(SQLiteConnection c, List<RelatorioSinc> relatorios, Dictionary<string, int> tarefas, Contadores m)
    {
        foreach (var r in relatorios)
        {
            if (!tarefas.TryGetValue(r.TarefaUid, out var tid)) continue;
            var atual = c.ExecuteScalar<long?>("SELECT AtualizadoEm FROM RelatorioConclusao WHERE TarefaId = ?1", tid);
            if (atual is { } a && a >= r.AtualizadoEm) continue;
            try
            {
                c.Execute("""
                    INSERT OR REPLACE INTO RelatorioConclusao (TarefaId, Resumo, Beneficiados, MinutosEconomizados, Frequencia, Pessoas, CriadoEm, AtualizadoEm)
                    VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)
                    """, tid, r.Resumo, r.Beneficiados, r.MinutosEconomizados, r.Frequencia, r.Pessoas, r.CriadoEm, r.AtualizadoEm);
                if (atual is null) m.Novos++; else m.Atualizados++;
            }
            catch (SQLiteException) { m.Ignorados++; }
        }
    }

    // ───────────────────────── linhas auxiliares ─────────────────────────

    private sealed class Contadores
    {
        public int Novos, Atualizados, Excluidos, Dias, Ignorados;
    }

    private sealed class TotalLinha
    {
        public int TarefaId { get; set; }
        public int Data { get; set; }
        public int Segundos { get; set; }
    }

    private sealed class FatiaLinha
    {
        public int TarefaId { get; set; }
        public int Data { get; set; }
        public string Dispositivo { get; set; } = "";
        public int Segundos { get; set; }
        public long AtualizadoEm { get; set; }
    }

    private sealed class IdUid
    {
        public int Id { get; set; }
        public string Uid { get; set; } = "";
    }

    private sealed class ProjetoLocal
    {
        public int Id { get; set; }
        public string Uid { get; set; } = "";
        public long AtualizadoEm { get; set; }
    }

    private sealed class TarefaLocal
    {
        public int Id { get; set; }
        public string Uid { get; set; } = "";
        public long AtualizadoEm { get; set; }
    }

    private sealed class CarimboLocal
    {
        public int Id { get; set; }
        public long AtualizadoEm { get; set; }
    }

    private sealed class RegistroLocal
    {
        public long Segundos { get; set; }
        public string? Observacao { get; set; }
    }
}
