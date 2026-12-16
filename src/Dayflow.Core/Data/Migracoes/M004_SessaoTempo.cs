namespace Dayflow.Core.Data.Migracoes;

// v4: sessões reais do cronômetro por dia civil (visão hora a hora "realizado").
// Fonte da verdade do TEMPO continua sendo RegistroDiario; isto só guarda QUANDO no dia o tempo aconteceu.
internal static class M004_SessaoTempo
{
    public static Migracao Criar() => new(4, "sessao_tempo",
    [
        """
        CREATE TABLE SessaoTempo (
            Id        INTEGER PRIMARY KEY AUTOINCREMENT,
            TarefaId  INTEGER NOT NULL REFERENCES Tarefa (Id) ON DELETE CASCADE,
            Data      INTEGER NOT NULL,                                       -- DayNumber (dia civil)
            InicioMin INTEGER NOT NULL CHECK (InicioMin BETWEEN 0 AND 1439),  -- minutos desde 00:00 (hora local)
            FimMin    INTEGER NOT NULL CHECK (FimMin BETWEEN 1 AND 1440),
            CHECK (FimMin > InicioMin)
        )
        """,
        "CREATE INDEX IX_SessaoTempo_Data_Inicio ON SessaoTempo (Data, InicioMin)",
        "CREATE INDEX IX_SessaoTempo_Tarefa ON SessaoTempo (TarefaId)",
    ]);
}
