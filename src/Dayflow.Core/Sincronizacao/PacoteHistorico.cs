using System.Text.Json.Serialization;

namespace Dayflow.Core.Sincronizacao;

// Formato do arquivo de histórico (.dayflow). JSON UTF-8, camelCase.
// Datas: DateOnly.DayNumber; instantes: DateTime.Ticks UTC (mesmas convenções do banco).
// Referências entre entidades usam Uid (estável entre aparelhos), nunca o Id local.
// As classes também servem de linha para sqlite-net (Query<T> mapeia por nome de coluna).

public sealed class PacoteHistorico
{
    public const string FormatoEsperado = "dayflow-historico";
    public const int VersaoAtual = 1;

    public string Formato { get; set; } = FormatoEsperado;
    public int Versao { get; set; } = VersaoAtual;
    public string Dispositivo { get; set; } = "";
    public string? NomeDispositivo { get; set; }
    public long GeradoEm { get; set; }
    public List<ProjetoSinc> Projetos { get; set; } = [];
    public List<RotinaSinc> Rotinas { get; set; } = [];
    public List<TarefaSinc> Tarefas { get; set; } = [];
    public List<TempoSinc> Tempos { get; set; } = [];
    public List<ObservacaoSinc> Observacoes { get; set; } = [];
    public List<SessaoSinc> Sessoes { get; set; } = [];
    public List<HorarioSinc> Horarios { get; set; } = [];
    public List<OrdemSinc> Ordens { get; set; } = [];
    public List<RelatorioSinc> Relatorios { get; set; } = [];
    public List<ExclusaoSinc> Exclusoes { get; set; } = [];
}

public sealed class ProjetoSinc
{
    public string Uid { get; set; } = "";
    public string Nome { get; set; } = "";
    public string Cor { get; set; } = "";
    public bool Ativo { get; set; }
    public long AtualizadoEm { get; set; }
}

public sealed class RotinaSinc
{
    public string Uid { get; set; } = "";
    public string Titulo { get; set; } = "";
    public string? Descricao { get; set; }
    public string? ProjetoUid { get; set; }
    public int DiasSemana { get; set; }
    public bool Ativa { get; set; }
    public int DataInicio { get; set; }
    public long CriadoEm { get; set; }
    public long AtualizadoEm { get; set; }
}

public sealed class TarefaSinc
{
    public string Uid { get; set; } = "";
    public string? ProjetoUid { get; set; }
    public string? RotinaUid { get; set; }
    public string Titulo { get; set; } = "";
    public string? Descricao { get; set; }
    public int DataInicio { get; set; }
    public int? DataFimPrevista { get; set; }
    public int Status { get; set; }
    public int? DataConclusao { get; set; }
    public long CriadoEm { get; set; }
    public long AtualizadoEm { get; set; }
}

/// <summary>Tempo de uma tarefa num dia, na fatia de um aparelho.</summary>
public sealed class TempoSinc
{
    public string TarefaUid { get; set; } = "";
    public int Data { get; set; }
    public string Dispositivo { get; set; } = "";
    public int Segundos { get; set; }
    public long AtualizadoEm { get; set; }
}

public sealed class ObservacaoSinc
{
    public string TarefaUid { get; set; } = "";
    public int Data { get; set; }
    public string Observacao { get; set; } = "";
}

public sealed class SessaoSinc
{
    public string TarefaUid { get; set; } = "";
    public int Data { get; set; }
    public int InicioMin { get; set; }
    public int FimMin { get; set; }
}

public sealed class HorarioSinc
{
    public string TarefaUid { get; set; } = "";
    public int Data { get; set; }
    public int InicioMin { get; set; }
    public int DuracaoMin { get; set; }
}

public sealed class OrdemSinc
{
    public string TarefaUid { get; set; } = "";
    public int Data { get; set; }
    public int Posicao { get; set; }
}

public sealed class RelatorioSinc
{
    public string TarefaUid { get; set; } = "";
    public string? Resumo { get; set; }
    public string? Beneficiados { get; set; }
    public int MinutosEconomizados { get; set; }
    public int Frequencia { get; set; }
    public int Pessoas { get; set; }
    public long CriadoEm { get; set; }
    public long AtualizadoEm { get; set; }
}

public sealed class ExclusaoSinc
{
    public string Uid { get; set; } = "";
    public int Tipo { get; set; }
    public long ExcluidoEm { get; set; }
}

/// <summary>Resultado da importação, para mostrar ao usuário.</summary>
public sealed record ResumoImportacao(
    string? Origem, int Novos, int Atualizados, int Excluidos, int DiasDeTempo, int Ignorados)
{
    public string Texto =>
        $"{Novos} novo(s), {Atualizados} atualizado(s), {Excluidos} excluído(s), " +
        $"tempo mesclado em {DiasDeTempo} dia(s) de tarefa" + (Ignorados > 0 ? $", {Ignorados} item(ns) ignorado(s) por conflito." : ".");
}

public sealed record ResumoExportacao(int Projetos, int Tarefas, int DiasDeTempo, long Bytes);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PacoteHistorico))]
internal sealed partial class ContextoJsonSinc : JsonSerializerContext;
