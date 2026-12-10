using System.Text.Json.Nodes;
using Cinder.Core;
using Microsoft.Data.Sqlite;

namespace Cinder.Tests;

public class SchemaTests
{
    static List<string> Master(Memory m) =>
        m.Sql.Rows("SELECT type, name, tbl_name, sql FROM sqlite_master ORDER BY name").Select(r => Py.JsonDumps(r.Values.ToList())).ToList();

    static List<string> Want(string key) => Vectors.Py[key]!.AsArray().Select(r => Py.JsonDumps(r)).ToList();

    [Fact]
    public void Fresh_db_schema_is_byte_equal_to_python()
    {
        using var m = new Memory(":memory:");
        Assert.Equal(Want("schema"), Master(m));
    }

    [Fact]
    public void Migrated_db_schema_is_byte_equal_to_python()
    {
        var dir = Directory.CreateTempSubdirectory("cinder-schema-").FullName;
        try
        {
            var path = Path.Join(dir, "old.db");
            using (var con = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
            {
                con.Open();
                using var cmd = con.CreateCommand();
                cmd.CommandText = """
CREATE TABLE facts (id INTEGER PRIMARY KEY, text TEXT NOT NULL, ts REAL NOT NULL);
CREATE VIRTUAL TABLE facts_fts USING fts5(text, content='facts', content_rowid='id');
CREATE TRIGGER facts_ai AFTER INSERT ON facts BEGIN INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text); END;
CREATE TRIGGER facts_ad AFTER DELETE ON facts BEGIN INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text); END;
CREATE TRIGGER facts_au AFTER UPDATE ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text);
    INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text);
END;
""";
                cmd.ExecuteNonQuery();
            }
            using var m = new Memory(path);
            Assert.Equal(Want("schema_migrated"), Master(m));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }
}
