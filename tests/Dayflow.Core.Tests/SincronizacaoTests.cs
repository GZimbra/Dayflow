using Dayflow.Core.Domain;
using Dayflow.Core.Services;
using Dayflow.Core.Sincronizacao;
using static Dayflow.Core.Tests.Ambiente;

namespace Dayflow.Core.Tests;

// Dois bancos = dois aparelhos (celular e PC). O relógio falso fica em 2026-03 (antes do relógio real),
// porque lápides e carimbos de projeto vêm de triggers que usam o relógio do SQLite.
public class SincronizacaoTests
{
    private static async Task<ResumoImportacao> Enviar(Ambiente de, Ambiente para)
    {
        using var mem = new MemoryStream();
        await de.Sinc.ExportarAsync(mem, "teste");
        mem.Position = 0;
        return await para.Sinc.ImportarAsync(mem);
    }

    private static Task<long> Segundos(Ambiente a, string titulo, DateOnly dia) =>
        a.Banco.LerAsync(c => c.ExecuteScalar<long>("""
            SELECT COALESCE(SUM(r.TempoGastoMin * 60 + r.SegundosResiduais), 0)
            FROM RegistroDiario r JOIN Tarefa t ON t.Id = r.TarefaId WHERE t.Titulo = ?1 AND r.Data = ?2
            """, titulo, dia.DayNumber));

    private static Task<int> Contar(Ambiente a, string tabela) =>
        a.Banco.LerAsync(c => c.ExecuteScalar<int>($"SELECT COUNT(*) FROM {tabela}"));

    private static Task<int> IdDe(Ambiente a, string titulo) =>
        a.Banco.LerAsync(c => c.ExecuteScalar<int>("SELECT Id FROM Tarefa WHERE Titulo = ?1", titulo));

    [Fact]
    public async Task Exporta_e_importa_tudo_e_reimportar_nao_duplica()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var p = await cel.Projetos.CriarAsync("Doca", "#F26A1B");
        var t = await cel.NovaTarefa("Inventário", D(2026, 3, 2), p, D(2026, 3, 6));
        await cel.Registros.LancarManualAsync(t, D(2026, 3, 2), 90, "contagem A");
        await cel.Horarios.DefinirAsync(t, D(2026, 3, 2), 9 * 60, 60);

        var r1 = await Enviar(cel, pc);
        Assert.Equal(2, r1.Novos);
        Assert.Equal(90 * 60, await Segundos(pc, "Inventário", D(2026, 3, 2)));
        Assert.Equal(1, await Contar(pc, "HorarioDia"));

        var r2 = await Enviar(cel, pc);
        Assert.Equal(0, r2.Novos);
        Assert.Equal(0, r2.Atualizados);
        Assert.Equal(1, await Contar(pc, "Tarefa"));
        Assert.Equal(1, await Contar(pc, "Projeto"));
        Assert.Equal(90 * 60, await Segundos(pc, "Inventário", D(2026, 3, 2)));
        var obs = await pc.Banco.LerAsync(c => c.ExecuteScalar<string>("SELECT Observacao FROM RegistroDiario"));
        Assert.Equal("contagem A", obs);
    }

    [Fact]
    public async Task Tempo_dos_dois_aparelhos_na_mesma_tarefa_e_dia_soma_sem_duplicar_na_ida_e_volta()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var t = await cel.NovaTarefa("Roteirização", D(2026, 3, 2));
        await cel.Registros.LancarManualAsync(t, D(2026, 3, 2), 30, null);
        await Enviar(cel, pc);

        await pc.Registros.LancarManualAsync(await IdDe(pc, "Roteirização"), D(2026, 3, 2), 45, null);
        await cel.Registros.LancarManualAsync(t, D(2026, 3, 2), 10, null);

        await Enviar(pc, cel);
        await Enviar(cel, pc);
        await Enviar(pc, cel); // ida e volta repetida: continua igual

        Assert.Equal((30 + 45 + 10) * 60, await Segundos(cel, "Roteirização", D(2026, 3, 2)));
        Assert.Equal((30 + 45 + 10) * 60, await Segundos(pc, "Roteirização", D(2026, 3, 2)));
    }

    [Fact]
    public async Task Reducao_de_tempo_feita_no_outro_aparelho_propaga()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var t = await cel.NovaTarefa("Etiquetas", D(2026, 3, 2));
        await cel.Registros.LancarManualAsync(t, D(2026, 3, 2), 60, null);
        await Enviar(cel, pc);

        cel.IrPara(2026, 3, 3, 12);
        pc.IrPara(2026, 3, 3, 12);
        var reg = (await pc.Registros.DaTarefaAsync(await IdDe(pc, "Etiquetas"))).Single();
        await pc.Registros.AjustarAsync(reg.Id, 20, null);
        await Enviar(pc, cel);

        Assert.Equal(20 * 60, await Segundos(cel, "Etiquetas", D(2026, 3, 2)));
    }

    [Fact]
    public async Task Edicao_mais_recente_vence()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var t = await cel.NovaTarefa("Original", D(2026, 3, 2));
        await Enviar(cel, pc);

        pc.IrPara(2026, 3, 2, 14);
        await pc.Tarefas.EditarAsync(await IdDe(pc, "Original"), new DadosTarefa("Editada no PC", null, null, D(2026, 3, 2), null));
        cel.IrPara(2026, 3, 2, 13);
        await cel.Tarefas.EditarAsync(t, new DadosTarefa("Editada no celular", null, null, D(2026, 3, 2), null));

        await Enviar(pc, cel);
        await Enviar(cel, pc);
        Assert.Equal(1, await IdDe(cel, "Editada no PC") > 0 ? 1 : 0);
        Assert.Equal(1, await IdDe(pc, "Editada no PC") > 0 ? 1 : 0);
        Assert.Equal(1, await Contar(cel, "Tarefa"));
    }

    [Fact]
    public async Task Exclusao_propaga_e_nao_volta()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var t = await cel.NovaTarefa("Descartável", D(2026, 3, 2));
        await cel.Registros.LancarManualAsync(t, D(2026, 3, 2), 15, null);
        await Enviar(cel, pc);

        await pc.Tarefas.ExcluirAsync(await IdDe(pc, "Descartável"));
        await Enviar(pc, cel);
        Assert.Equal(0, await Contar(cel, "Tarefa"));

        await Enviar(cel, pc); // celular não ressuscita a tarefa no PC
        Assert.Equal(0, await Contar(pc, "Tarefa"));
        Assert.Equal(0, await Contar(pc, "RegistroDiario"));
    }

    [Fact]
    public async Task Edicao_depois_da_exclusao_remota_sobrevive()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var t = await cel.NovaTarefa("Disputada", D(2026, 3, 2));
        await Enviar(cel, pc);

        await pc.Tarefas.ExcluirAsync(await IdDe(pc, "Disputada"));   // lápide com o relógio real
        cel.IrParaUtc(DateTime.UtcNow.AddDays(30));                    // edição depois da exclusão
        await cel.Tarefas.EditarAsync(t, new DadosTarefa("Disputada v2", null, null, D(2026, 3, 2), null));

        await Enviar(pc, cel);
        Assert.Equal(1, await Contar(cel, "Tarefa"));
        await Enviar(cel, pc);
        Assert.True(await IdDe(pc, "Disputada v2") > 0);
    }

    [Fact]
    public async Task Projeto_com_mesmo_nome_nos_dois_aparelhos_vira_um_so_e_converge_o_uid()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        await cel.Projetos.CriarAsync("Cliente X", "#111111");
        await pc.Projetos.CriarAsync("cliente x", "#F26A1B");

        await Enviar(cel, pc);
        await Enviar(pc, cel);
        Assert.Equal(1, await Contar(cel, "Projeto"));
        Assert.Equal(1, await Contar(pc, "Projeto"));
        var u1 = await cel.Banco.LerAsync(c => c.ExecuteScalar<string>("SELECT Uid FROM Projeto"));
        var u2 = await pc.Banco.LerAsync(c => c.ExecuteScalar<string>("SELECT Uid FROM Projeto"));
        Assert.Equal(u1, u2);
    }

    [Fact]
    public async Task Instancia_da_mesma_rotina_no_mesmo_dia_nao_duplica()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        cel.IrPara(2026, 3, 2, 9);
        pc.IrPara(2026, 3, 2, 9);
        await cel.Rotinas.CriarAsync(new DadosRotina("Checklist", null, null, DiasSemana.Uteis, D(2026, 3, 2)));
        await Enviar(cel, pc);              // rotina chega ao PC

        cel.IrPara(2026, 3, 3, 9);
        pc.IrPara(2026, 3, 3, 9);
        await cel.Tarefas.DoDiaAsync(D(2026, 3, 3));   // cada aparelho materializa a instância de terça
        await pc.Tarefas.DoDiaAsync(D(2026, 3, 3));
        await cel.Registros.LancarManualAsync(await IdDe(cel, "Checklist"), D(2026, 3, 3), 5, null);
        await pc.Registros.LancarManualAsync(await IdDe(pc, "Checklist"), D(2026, 3, 3), 7, null);

        await Enviar(cel, pc);
        await Enviar(pc, cel);
        Assert.Equal(1, await Contar(cel, "Tarefa"));
        Assert.Equal(1, await Contar(pc, "Tarefa"));
        Assert.Equal(12 * 60, await Segundos(cel, "Checklist", D(2026, 3, 3)));
        Assert.Equal(12 * 60, await Segundos(pc, "Checklist", D(2026, 3, 3)));
    }

    [Fact]
    public async Task Relatorio_de_conclusao_viaja_com_a_tarefa()
    {
        await using var cel = new Ambiente();
        await using var pc = new Ambiente();
        var p = await cel.Projetos.CriarAsync("Automação", "#F26A1B");
        var t = await cel.NovaTarefa("Script de etiquetas", D(2026, 3, 2), p);
        await cel.Tarefas.ConcluirAsync(t);
        await cel.Conclusoes.SalvarAsync(t, "Gera etiquetas", "Expedição", 10, FrequenciaEconomia.PorDia, 3);
        await Enviar(cel, pc);
        Assert.Equal(1, await Contar(pc, "RelatorioConclusao"));
        Assert.Equal(1, await pc.Banco.LerAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM Tarefa WHERE Status = 2")));
    }

    [Fact]
    public async Task Arquivo_do_proprio_aparelho_e_arquivo_invalido_sao_recusados()
    {
        await using var cel = new Ambiente();
        using var mem = new MemoryStream();
        await cel.Sinc.ExportarAsync(mem, null);
        mem.Position = 0;
        var e1 = await Assert.ThrowsAsync<RegraDeNegocioException>(() => cel.Sinc.ImportarAsync(mem));
        Assert.Equal("sinc.mesmo_aparelho", e1.Codigo);

        using var lixo = new MemoryStream("{\"formato\":\"outro\"}"u8.ToArray());
        var e2 = await Assert.ThrowsAsync<RegraDeNegocioException>(() => cel.Sinc.ImportarAsync(lixo));
        Assert.Equal("sinc.invalido", e2.Codigo);
    }

    [Fact]
    public async Task Migracao_preenche_uid_de_dados_existentes_e_de_linhas_novas()
    {
        await using var a = new Ambiente();
        await a.Projetos.CriarAsync("P", "#111111");
        await a.NovaTarefa("T", D(2026, 3, 2));
        Assert.Equal(0, await a.Banco.LerAsync(c => c.ExecuteScalar<int>(
            "SELECT (SELECT COUNT(*) FROM Projeto WHERE Uid IS NULL OR AtualizadoEm = 0) + (SELECT COUNT(*) FROM Tarefa WHERE Uid IS NULL)")));
    }
}
