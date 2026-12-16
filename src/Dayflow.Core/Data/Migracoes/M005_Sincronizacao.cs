namespace Dayflow.Core.Data.Migracoes;

// v5: base para compartilhar o histórico entre aparelhos (celular <-> PC) por arquivo.
//  - Uid estável (128 bits aleatórios) em Projeto/Rotina/Tarefa: o Id INTEGER é local e colide entre aparelhos.
//  - Projeto ganha AtualizadoEm (last-writer-wins na mesclagem).
//  - SincExclusao: lápide de exclusão (senão o item apagado volta na próxima importação).
//  - SincRegistro: tempo de cada (tarefa, dia) separado por aparelho de origem. Soma das fatias = RegistroDiario.
//    Sem isso, mesclar totais vira "max" (perde tempo) ou "soma" (duplica a cada importação).
//  - Triggers preenchem Uid/AtualizadoEm/lápide: os serviços existentes não mudam.
internal static class M005_Sincronizacao
{
    // DateTime.Ticks UTC a partir do relógio do SQLite (julianday de 0001-01-01 = 1721425.5).
    internal const string AgoraTicks = "(CAST((julianday('now') - 1721425.5) * 86400000 AS INTEGER) * 10000)";
    private const string NovoUid = "lower(hex(randomblob(16)))";

    public static Migracao Criar() => new(5, "sincronizacao",
    [
        "ALTER TABLE Projeto ADD COLUMN Uid TEXT NULL",
        "ALTER TABLE Projeto ADD COLUMN AtualizadoEm INTEGER NOT NULL DEFAULT 0",
        "ALTER TABLE Rotina ADD COLUMN Uid TEXT NULL",
        "ALTER TABLE Tarefa ADD COLUMN Uid TEXT NULL",
        $"UPDATE Projeto SET Uid = {NovoUid}, AtualizadoEm = {AgoraTicks}",
        $"UPDATE Rotina SET Uid = {NovoUid}",
        $"UPDATE Tarefa SET Uid = {NovoUid}",
        "CREATE UNIQUE INDEX UX_Projeto_Uid ON Projeto (Uid)",
        "CREATE UNIQUE INDEX UX_Rotina_Uid ON Rotina (Uid)",
        "CREATE UNIQUE INDEX UX_Tarefa_Uid ON Tarefa (Uid)",

        // Uid em toda linha nova (os INSERTs dos serviços não conhecem a coluna).
        $"""
        CREATE TRIGGER TG_Projeto_Novo AFTER INSERT ON Projeto WHEN NEW.Uid IS NULL OR NEW.AtualizadoEm = 0
        BEGIN
            UPDATE Projeto SET Uid = COALESCE(NEW.Uid, {NovoUid}),
                               AtualizadoEm = CASE NEW.AtualizadoEm WHEN 0 THEN {AgoraTicks} ELSE NEW.AtualizadoEm END
            WHERE Id = NEW.Id;
        END
        """,
        $"CREATE TRIGGER TG_Rotina_Novo AFTER INSERT ON Rotina WHEN NEW.Uid IS NULL BEGIN UPDATE Rotina SET Uid = {NovoUid} WHERE Id = NEW.Id; END",
        $"CREATE TRIGGER TG_Tarefa_Novo AFTER INSERT ON Tarefa WHEN NEW.Uid IS NULL BEGIN UPDATE Tarefa SET Uid = {NovoUid} WHERE Id = NEW.Id; END",

        // Projeto não tinha carimbo: qualquer edição que não o informe recebe "agora".
        $"""
        CREATE TRIGGER TG_Projeto_Editado AFTER UPDATE OF Nome, Cor, Ativo ON Projeto
        WHEN NEW.AtualizadoEm = OLD.AtualizadoEm
        BEGIN
            UPDATE Projeto SET AtualizadoEm = {AgoraTicks} WHERE Id = NEW.Id;
        END
        """,

        """
        CREATE TABLE SincExclusao (
            Uid        TEXT    PRIMARY KEY,
            Tipo       INTEGER NOT NULL CHECK (Tipo IN (1, 2, 3)),  -- 1 projeto, 2 rotina, 3 tarefa
            ExcluidoEm INTEGER NOT NULL                             -- ticks UTC
        ) WITHOUT ROWID
        """,
        $"CREATE TRIGGER TG_Projeto_Excluido AFTER DELETE ON Projeto WHEN OLD.Uid IS NOT NULL BEGIN INSERT OR REPLACE INTO SincExclusao VALUES (OLD.Uid, 1, {AgoraTicks}); END",
        $"CREATE TRIGGER TG_Rotina_Excluida AFTER DELETE ON Rotina WHEN OLD.Uid IS NOT NULL BEGIN INSERT OR REPLACE INTO SincExclusao VALUES (OLD.Uid, 2, {AgoraTicks}); END",
        $"CREATE TRIGGER TG_Tarefa_Excluida AFTER DELETE ON Tarefa WHEN OLD.Uid IS NOT NULL BEGIN INSERT OR REPLACE INTO SincExclusao VALUES (OLD.Uid, 3, {AgoraTicks}); END",

        """
        CREATE TABLE SincRegistro (
            TarefaId     INTEGER NOT NULL REFERENCES Tarefa (Id) ON DELETE CASCADE,
            Data         INTEGER NOT NULL,                                  -- DayNumber
            Dispositivo  TEXT    NOT NULL,
            Segundos     INTEGER NOT NULL CHECK (Segundos BETWEEN 0 AND 86400),
            AtualizadoEm INTEGER NOT NULL,                                  -- ticks UTC
            PRIMARY KEY (TarefaId, Data, Dispositivo)
        ) WITHOUT ROWID
        """,

        "CREATE TABLE SincConfig (Chave TEXT PRIMARY KEY, Valor TEXT NOT NULL) WITHOUT ROWID",
        "INSERT INTO SincConfig (Chave, Valor) VALUES ('dispositivo', lower(hex(randomblob(8))))",
    ]);
}
