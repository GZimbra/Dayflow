using static Dayflow.Core.Tests.Ambiente;

namespace Dayflow.Core.Tests;

public sealed class SessoesTests
{
    [Fact]
    public async Task Pausar_grava_sessao_com_horario_local_do_dia()
    {
        await using var a = new Ambiente();
        a.IrPara(2026, 3, 2, 8);
        var id = await a.NovaTarefa("Mapear tags", D(2026, 3, 2));
        a.IrPara(2026, 3, 2, 9, 10);
        await a.Cronometro.IniciarAsync(id);
        a.IrPara(2026, 3, 2, 10, 25);
        await a.Cronometro.PausarAsync();

        var s = Assert.Single(await a.Horarios.SessoesDoDiaAsync(D(2026, 3, 2)));
        Assert.Equal((id, 9 * 60 + 10, 10 * 60 + 25), (s.TarefaId, s.InicioMin, s.FimMin));
    }

    [Fact]
    public async Task Sessao_atravessando_meia_noite_vira_dois_blocos()
    {
        await using var a = new Ambiente();
        a.IrPara(2026, 3, 2, 8);
        var id = await a.NovaTarefa("Plantão", D(2026, 3, 2));
        a.IrPara(2026, 3, 2, 23, 30);
        await a.Cronometro.IniciarAsync(id);
        a.IrPara(2026, 3, 3, 0, 40);
        await a.Cronometro.PausarAsync();

        var d1 = Assert.Single(await a.Horarios.SessoesDoDiaAsync(D(2026, 3, 2)));
        var d2 = Assert.Single(await a.Horarios.SessoesDoDiaAsync(D(2026, 3, 3)));
        Assert.Equal((23 * 60 + 30, 1440), (d1.InicioMin, d1.FimMin));
        Assert.Equal((0, 40), (d2.InicioMin, d2.FimMin));
    }

    [Fact]
    public async Task Sessao_curta_nao_vira_bloco_mas_tempo_e_somado()
    {
        await using var a = new Ambiente();
        a.IrPara(2026, 3, 2, 8);
        var id = await a.NovaTarefa("Rápida", D(2026, 3, 2));
        a.IrPara(2026, 3, 2, 9, 0, 0);
        await a.Cronometro.IniciarAsync(id);
        a.IrPara(2026, 3, 2, 9, 0, 20);
        await a.Cronometro.PausarAsync();

        Assert.Empty(await a.Horarios.SessoesDoDiaAsync(D(2026, 3, 2)));
    }

    [Fact]
    public async Task Excluir_tarefa_remove_sessoes_em_cascata()
    {
        await using var a = new Ambiente();
        a.IrPara(2026, 3, 2, 8);
        var id = await a.NovaTarefa("Temporária", D(2026, 3, 2));
        await a.Cronometro.IniciarAsync(id);
        a.IrPara(2026, 3, 2, 9);
        await a.Cronometro.PausarAsync();
        await a.Tarefas.ExcluirAsync(id);

        Assert.Empty(await a.Horarios.SessoesDoDiaAsync(D(2026, 3, 2)));
    }
}
