using System.Text;
using Microsoft.Data.Sqlite;

namespace Cinder.Core;

public sealed record SqlResult(int RowCount, long LastRowId);

public sealed class SqlDb : IDisposable
{
    readonly SqliteConnection con;
    readonly object gate = new();

    public SqlDb(string path, Func<long>? sqlRandom = null)
    {
        Path = path;
        var source = path == ":memory:" ? ":memory:" : path;
        con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Pooling = false }.ToString());
        con.Open();
        if (sqlRandom != null) con.CreateFunction("random", sqlRandom);
    }

    public string Path { get; }

    public SqliteConnection Connection => con;

    static string Positional(string sql, int count)
    {
        if (count == 0) return sql;
        var sb = new StringBuilder(sql.Length + count * 3);
        var n = 0;
        char? quote = null;
        foreach (var c in sql)
        {
            if (quote != null)
            {
                if (c == quote) quote = null;
                sb.Append(c);
            }
            else if (c is '\'' or '"')
            {
                quote = c;
                sb.Append(c);
            }
            else if (c == '?')
            {
                n++;
                sb.Append("@p").Append(n);
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    SqliteCommand Command(string sql, IReadOnlyList<object?> args)
    {
        var cmd = con.CreateCommand();
        cmd.CommandText = Positional(sql, args.Count);
        for (var i = 0; i < args.Count; i++) cmd.Parameters.AddWithValue("@p" + (i + 1), Bind(args[i]));
        return cmd;
    }

    static object Bind(object? v) => v switch
    {
        null => DBNull.Value,
        bool b => b ? 1L : 0L,
        int i => (long)i,
        long l => l,
        double d => d,
        float f => (double)f,
        string s => s,
        byte[] bytes => bytes,
        _ => Py.Str(v),
    };

    static object? Read(SqliteDataReader r, int i)
    {
        if (r.IsDBNull(i)) return null;
        var v = r.GetValue(i);
        return v switch
        {
            int x => (long)x,
            _ => v,
        };
    }

    public List<Row> Rows(string sql, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            var rows = new List<Row>();
            while (r.Read())
            {
                var row = new Row();
                for (var i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = Read(r, i);
                rows.Add(row);
            }
            return rows;
        }
    }

    public Row? Row(string sql, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var row = new Row();
            for (var i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = Read(r, i);
            return row;
        }
    }

    public object? Scalar(string sql, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r, 0) : null;
        }
    }

    public SqlResult Exec(string sql, params object?[] args)
    {
        lock (gate)
        {
            using var cmd = Command(sql, args);
            var n = cmd.ExecuteNonQuery();
            using var last = con.CreateCommand();
            last.CommandText = "SELECT last_insert_rowid()";
            return new SqlResult(n, (long)(last.ExecuteScalar() ?? 0L));
        }
    }

    public void Script(string sql)
    {
        lock (gate)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    public void Transaction(Action work)
    {
        lock (gate)
        {
            using (var begin = con.CreateCommand())
            {
                begin.CommandText = "BEGIN";
                begin.ExecuteNonQuery();
            }
            try
            {
                work();
                using var end = con.CreateCommand();
                end.CommandText = "COMMIT";
                end.ExecuteNonQuery();
            }
            catch
            {
                using var undo = con.CreateCommand();
                undo.CommandText = "ROLLBACK";
                undo.ExecuteNonQuery();
                throw;
            }
        }
    }

    public void Commit()
    {
    }

    public void Dispose() => con.Dispose();
}
