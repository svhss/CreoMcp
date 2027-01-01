using System.Globalization;
using System.Text.Json;
using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Errors;
using Microsoft.Data.Sqlite;

namespace CreoMcp.Library;

/// <summary>
/// The SQLite database of the drawing library. The Indexer writes it, the MCP server only reads it. Raw facts and derived
/// facts are JSON in separate tables, so the rules can run again without Creo; what a search filters on has columns.
/// </summary>
public sealed class LibraryStore : IDisposable
{
    /// <summary>Version of the tables, kept in SQLite's user_version.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Version of the reading of drawings. Raise it when more or other raw facts are read: drawings are read again.</summary>
    public const int ExtractorVersion = 4;

    private const string Schema = """
        CREATE TABLE drawing (
            id INTEGER PRIMARY KEY,
            path TEXT NOT NULL COLLATE NOCASE UNIQUE,
            file_version INTEGER NOT NULL,
            size_bytes INTEGER NOT NULL,
            modified_utc TEXT NOT NULL,
            hash TEXT NOT NULL,
            tags TEXT NOT NULL,
            quality TEXT,
            extractor_version INTEGER NOT NULL,
            status TEXT NOT NULL,
            error TEXT,
            read_utc TEXT NOT NULL
        );
        CREATE INDEX drawing_status ON drawing(status);
        CREATE TABLE raw (
            drawing_id INTEGER PRIMARY KEY REFERENCES drawing(id) ON DELETE CASCADE,
            file_name TEXT NOT NULL,
            model_file TEXT NOT NULL,
            data TEXT NOT NULL
        );
        CREATE TABLE derived (
            drawing_id INTEGER PRIMARY KEY REFERENCES drawing(id) ON DELETE CASCADE,
            rules_version INTEGER NOT NULL,
            shape TEXT NOT NULL,
            fingerprint TEXT NOT NULL,
            data TEXT NOT NULL
        );
        CREATE INDEX derived_shape ON derived(shape);
        """;

    private const string SelectDrawing = """
        SELECT d.id, d.path, d.file_version, d.size_bytes, d.modified_utc, d.hash, d.tags, d.quality, d.extractor_version, d.status, d.error,
               d.read_utc, r.data, v.data
        FROM drawing d LEFT JOIN raw r ON r.drawing_id = d.id LEFT JOIN derived v ON v.drawing_id = d.id
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SqliteConnection _db;

    private LibraryStore(SqliteConnection db) => _db = db;

    /// <summary>Opens the database for writing (the Indexer), and makes it when there is none.</summary>
    public static LibraryStore OpenForWriting(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var db = Connect(path, SqliteOpenMode.ReadWriteCreate);
        try
        {
            if (VersionOf(db, path) == 0 && Scalar(db, "SELECT count(*) FROM sqlite_master") == 0)
            {
                using var t = db.BeginTransaction();
                Execute(db, t, Schema);
                Execute(db, t, $"PRAGMA user_version = {SchemaVersion}");
                t.Commit();
            }
            CheckVersion(db, path);
            return new LibraryStore(db);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>Opens the database read-only (the MCP server). LIBRARY_NOT_AVAILABLE when it is missing or of another version.</summary>
    public static LibraryStore OpenForReading(string path)
    {
        if (!File.Exists(path))
            throw new CreoException(ErrorCode.LibraryNotAvailable, $"There is no drawing library yet ({path}).",
                "Work without examples. The user can make the library with creomcp-index; all other tools work without it.");
        var db = Connect(path, SqliteOpenMode.ReadOnly);
        try
        {
            CheckVersion(db, path);
            return new LibraryStore(db);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    // ---------------------------------------------------------------- writing

    /// <summary>
    /// True when a file with the same version, size and time was handled before, so that it need not be opened to compare
    /// its hash. The same exceptions as in <see cref="NeedsReading"/>.
    /// </summary>
    public bool IsKnown(string path, int version, long size, DateTime modifiedUtc, bool retryFailed = false)
    {
        using var c = Command("SELECT hash FROM drawing WHERE path = $path AND file_version = $version AND size_bytes = $size AND modified_utc = $modified",
            ("$path", path), ("$version", version), ("$size", size), ("$modified", Time(modifiedUtc)));
        return c.ExecuteScalar() is string hash && !NeedsReading(path, hash, retryFailed);
    }

    /// <summary>
    /// False when the drawing is stored and has not changed, or when the user removed it. A missing part is checked again each time (it may be there now);
    /// failed and crashed drawings only with <paramref name="retryFailed"/>.
    /// </summary>
    public bool NeedsReading(string path, string hash, bool retryFailed = false)
    {
        using var c = Command("SELECT hash, extractor_version, status FROM drawing WHERE path = $path", ("$path", path));
        using var r = c.ExecuteReader();
        if (!r.Read()) return true;
        if (r.GetString(2) == DrawingStatus.Removed) return false;
        if (r.GetString(0) != hash || r.GetInt32(1) != ExtractorVersion) return true;
        return r.GetString(2) switch
        {
            DrawingStatus.SkippedMissingModel => true,
            DrawingStatus.Failed or DrawingStatus.Crashed => retryFailed,
            _ => false,
        };
    }

    /// <summary>Stores a drawing that was read, with the facts derived from it. Replaces an earlier entry for the same path.</summary>
    public long SaveDone(DrawingSource source, RawDrawing raw)
    {
        var derived = DrawingRules.Derive(raw);
        using var t = _db.BeginTransaction();
        var id = SaveSource(t, source, DrawingStatus.Done, null);
        Execute(_db, t, "INSERT INTO raw (drawing_id, file_name, model_file, data) VALUES ($id, $file, $model, $data)",
            ("$id", id), ("$file", raw.FileName), ("$model", raw.ModelFile), ("$data", JsonSerializer.Serialize(raw, Json)));
        SaveDerived(t, id, derived);
        t.Commit();
        return id;
    }

    /// <summary>Stores that a drawing was not read, and why. Facts from an earlier reading are removed.</summary>
    public long SaveNotRead(DrawingSource source, string status, string? reason)
    {
        if (status == DrawingStatus.Done) throw new ArgumentException("Use SaveDone for a drawing that was read.", nameof(status));
        using var t = _db.BeginTransaction();
        var id = SaveSource(t, source, status, reason);
        t.Commit();
        return id;
    }

    /// <summary>
    /// The drawings the user does not want as examples: exactly these are removed, and removed ones that are not in the list
    /// come back. A path that is not in the library with facts is returned as unknown, and then nothing is changed.
    /// </summary>
    public (int Removed, int Restored, IReadOnlyList<string> Unknown) SetRemoved(IEnumerable<string> paths)
    {
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stored = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var c = Command("SELECT path, status FROM drawing WHERE status IN ($done, $removed)", ("$done", DrawingStatus.Done), ("$removed", DrawingStatus.Removed)))
        using (var r = c.ExecuteReader())
            while (r.Read()) stored[r.GetString(0)] = r.GetString(1);
        var unknown = wanted.Where(p => !stored.ContainsKey(p)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0) return (0, 0, unknown);

        using var t = _db.BeginTransaction();
        int removed = 0, restored = 0;
        foreach (var (path, status) in stored)
        {
            var next = wanted.Contains(path) ? DrawingStatus.Removed : DrawingStatus.Done;
            if (next == status) continue;
            Execute(_db, t, "UPDATE drawing SET status = $status WHERE path = $path", ("$status", next), ("$path", path));
            if (next == DrawingStatus.Removed) removed++; else restored++;
        }
        t.Commit();
        return (removed, restored, []);
    }

    /// <summary>Tags and quality come from the config: they can change while the drawing does not.</summary>
    public void UpdateLabels(string path, IReadOnlyList<string> tags, string? quality)
    {
        using var c = Command("UPDATE drawing SET tags = $tags, quality = $quality WHERE path = $path AND (tags IS NOT $tags OR quality IS NOT $quality)",
            ("$path", path), ("$tags", JsonSerializer.Serialize(tags, Json)), ("$quality", quality));
        c.ExecuteNonQuery();
    }

    /// <summary>Runs the rules again on the stored raw facts, without Creo. Returns the number of drawings calculated.</summary>
    /// <param name="all">Also drawings that already have the current rules version.</param>
    public int DeriveAgain(bool all = false)
    {
        var ids = new List<long>();
        using (var c = Command("SELECT r.drawing_id FROM raw r LEFT JOIN derived v ON v.drawing_id = r.drawing_id WHERE $all OR v.rules_version IS NOT $version",
                   ("$all", all ? 1 : 0), ("$version", DrawingRules.Version)))
        using (var r = c.ExecuteReader())
            while (r.Read()) ids.Add(r.GetInt64(0));

        using var t = _db.BeginTransaction();
        foreach (var id in ids)
        {
            string data;
            using (var c = Command("SELECT data FROM raw WHERE drawing_id = $id", ("$id", id)))
            {
                c.Transaction = t;
                data = (string)c.ExecuteScalar()!;
            }
            Execute(_db, t, "DELETE FROM derived WHERE drawing_id = $id", ("$id", id));
            SaveDerived(t, id, DrawingRules.Derive(JsonSerializer.Deserialize<RawDrawing>(data, Json)!));
        }
        t.Commit();
        return ids.Count;
    }

    private long SaveSource(SqliteTransaction t, DrawingSource s, string status, string? error)
    {
        // The id stays the same when a drawing is read again; its old facts go.
        using var c = Command("""
            INSERT INTO drawing (path, file_version, size_bytes, modified_utc, hash, tags, quality, extractor_version, status, error, read_utc)
            VALUES ($path, $version, $size, $modified, $hash, $tags, $quality, $extractor, $status, $error, $read)
            ON CONFLICT(path) DO UPDATE SET file_version = excluded.file_version, size_bytes = excluded.size_bytes, modified_utc = excluded.modified_utc,
                hash = excluded.hash, tags = excluded.tags, quality = excluded.quality, extractor_version = excluded.extractor_version,
                status = excluded.status, error = excluded.error, read_utc = excluded.read_utc
            RETURNING id
            """,
            ("$path", s.Path), ("$version", s.Version), ("$size", s.SizeBytes), ("$modified", Time(s.ModifiedUtc)), ("$hash", s.Hash),
            ("$tags", JsonSerializer.Serialize(s.Tags, Json)), ("$quality", s.Quality), ("$extractor", ExtractorVersion), ("$status", status),
            ("$error", error), ("$read", Time(DateTime.UtcNow)));
        c.Transaction = t;
        var id = (long)c.ExecuteScalar()!;
        Execute(_db, t, "DELETE FROM raw WHERE drawing_id = $id", ("$id", id));
        Execute(_db, t, "DELETE FROM derived WHERE drawing_id = $id", ("$id", id));
        return id;
    }

    private void SaveDerived(SqliteTransaction t, long id, DerivedDrawing d) =>
        Execute(_db, t, "INSERT INTO derived (drawing_id, rules_version, shape, fingerprint, data) VALUES ($id, $version, $shape, $fingerprint, $data)",
            ("$id", id), ("$version", d.RulesVersion), ("$shape", d.Part.Shape), ("$fingerprint", JsonSerializer.Serialize(d.Part, Json)),
            ("$data", JsonSerializer.Serialize(d, Json)));

    // ---------------------------------------------------------------- reading

    /// <summary>One drawing with all its stored facts, or null.</summary>
    public StoredDrawing? Get(long id) => One(SelectDrawing + " WHERE d.id = $id", ("$id", id));

    public StoredDrawing? Get(string path) => One(SelectDrawing + " WHERE d.path = $path", ("$path", path));

    /// <summary>Number of drawings per status, for the report.</summary>
    public IReadOnlyDictionary<string, int> CountByStatus() => Count("SELECT status, count(*) FROM drawing GROUP BY status");

    /// <summary>Number of read drawings per shape class, for the report.</summary>
    public IReadOnlyDictionary<string, int> CountByShape() => Count($"SELECT v.shape, count(*) FROM derived v JOIN drawing d ON d.id = v.drawing_id WHERE d.status = '{DrawingStatus.Done}' GROUP BY v.shape");

    /// <summary>Drawings whose conclusions come from another version of the rules than this program has.</summary>
    public int CountOldRules()
    {
        using var c = Command("SELECT count(*) FROM derived WHERE rules_version <> $version", ("$version", DrawingRules.Version));
        return (int)(long)c.ExecuteScalar()!;
    }

    /// <summary>The drawings without facts, and why, for the report.</summary>
    public IReadOnlyList<(string Path, string Status, string? Reason)> NotRead()
    {
        using var c = Command("SELECT path, status, error FROM drawing WHERE status <> $done ORDER BY path", ("$done", DrawingStatus.Done));
        using var r = c.ExecuteReader();
        var result = new List<(string, string, string?)>();
        while (r.Read()) result.Add((r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        return result;
    }

    /// <summary>
    /// Drawings of parts like this one: those of the newest standard first, then the closest. Empty when no part is close enough: weak matches are not examples.
    /// </summary>
    /// <param name="excludeModel">File name of the part itself, so that its own drawing is not its example.</param>
    public IReadOnlyList<DrawingMatch> FindSimilar(PartFingerprint part, int limit = 5, string? excludeModel = null, double maxDistance = PartSimilarity.MaxDistance)
    {
        if (limit < 1) throw new CreoException(ErrorCode.InvalidArgument, $"limit {limit} is not valid.", "Give a number from 1, e.g. 5.");
        using var c = Command("""
            SELECT d.id, d.path, r.file_name, r.model_file, v.fingerprint, d.quality
            FROM derived v JOIN drawing d ON d.id = v.drawing_id JOIN raw r ON r.drawing_id = v.drawing_id
            WHERE v.shape = $shape AND d.status = $done
            """, ("$shape", part.Shape), ("$done", DrawingStatus.Done));
        using var r = c.ExecuteReader();
        var matches = new List<(DrawingMatch Match, string Fingerprint)>();
        while (r.Read())
        {
            if (excludeModel is not null && string.Equals(r.GetString(3), excludeModel, StringComparison.OrdinalIgnoreCase)) continue;
            var other = JsonSerializer.Deserialize<PartFingerprint>(r.GetString(4), Json)!;
            if (PartSimilarity.Compare(part, other) is not { } s || s.Distance > maxDistance) continue;
            matches.Add((new DrawingMatch(r.GetInt64(0), r.GetString(1), r.GetString(2), s.Distance, s.Reasons, other,
                !r.IsDBNull(5) && r.GetString(5) == DrawingQuality.NewestStandard), r.GetString(4)));
        }
        // A copy of a project folder has the same drawings again: one of them is enough.
        return matches.OrderByDescending(m => m.Match.NewestStandard).ThenBy(m => m.Match.Distance).ThenBy(m => m.Match.Path, StringComparer.OrdinalIgnoreCase)
            .DistinctBy(m => (m.Match.FileName.ToUpperInvariant(), m.Fingerprint)).Where(m => SaysHow(Get(m.Match.Id))).Take(limit).Select(m => m.Match).ToList();
    }

    /// <summary>All drawings of the newest standard that show a part of this shape class, each once.</summary>
    /// <param name="excludeModel">File name of the part itself, so that its own drawing does not count.</param>
    public IReadOnlyList<StoredDrawing> NewestStandard(string shape, string? excludeModel = null)
    {
        var ids = new List<long>();
        using (var c = Command("SELECT d.id FROM drawing d JOIN derived v ON v.drawing_id = d.id WHERE v.shape = $shape AND d.status = $done AND d.quality = $quality ORDER BY d.id",
                   ("$shape", shape), ("$done", DrawingStatus.Done), ("$quality", DrawingQuality.NewestStandard)))
        using (var r = c.ExecuteReader())
            while (r.Read()) ids.Add(r.GetInt64(0));
        return ids.Select(id => Get(id)!).Where(d => SaysHow(d) && !string.Equals(d.Raw!.ModelFile, excludeModel, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(d => (d.Raw!.FileName.ToUpperInvariant(), JsonSerializer.Serialize(d.Derived!.Part, Json))).ToList();
    }

    /// <summary>A sheet without dimensions and hole notes (bought parts, unfinished drawings) is no example.</summary>
    private static bool SaysHow(StoredDrawing? drawing) => drawing?.Derived is { } d && (d.Dimensions.Count > 0 || d.Notes.Any(n => n.Kind == NoteKind.HoleNote));

    private StoredDrawing? One(string sql, (string, object?) arg)
    {
        using var c = Command(sql, arg);
        using var r = c.ExecuteReader();
        if (!r.Read()) return null;
        return new StoredDrawing
        {
            Id = r.GetInt64(0),
            Source = new DrawingSource
            {
                Path = r.GetString(1), Version = r.GetInt32(2), SizeBytes = r.GetInt64(3), ModifiedUtc = Time(r.GetString(4)), Hash = r.GetString(5),
                Tags = JsonSerializer.Deserialize<List<string>>(r.GetString(6), Json)!, Quality = Text(7),
            },
            ExtractorVersion = r.GetInt32(8), Status = r.GetString(9), Error = Text(10), ReadUtc = Time(r.GetString(11)),
            Raw = Text(12) is { } raw ? JsonSerializer.Deserialize<RawDrawing>(raw, Json) : null,
            Derived = Text(13) is { } derived ? JsonSerializer.Deserialize<DerivedDrawing>(derived, Json) : null,
        };

        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
    }

    private Dictionary<string, int> Count(string sql)
    {
        using var c = Command(sql);
        using var r = c.ExecuteReader();
        var result = new Dictionary<string, int>();
        while (r.Read()) result[r.GetString(0)] = r.GetInt32(1);
        return result;
    }

    // ---------------------------------------------------------------- helpers

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        // No pooling: the file must be free when the store is disposed.
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        db.Open();
        return db;
    }

    private static void CheckVersion(SqliteConnection db, string path)
    {
        var version = VersionOf(db, path);
        if (version == SchemaVersion) return;
        throw new CreoException(ErrorCode.LibraryNotAvailable, $"The drawing library {path} has version {version}; this program needs version {SchemaVersion}.",
            "Ask the user to use the creomcp-index and the server of the same build. All other tools work without the library.");
    }

    private static long VersionOf(SqliteConnection db, string path)
    {
        try
        {
            return Scalar(db, "PRAGMA user_version");
        }
        catch (SqliteException ex)
        {
            throw new CreoException(ErrorCode.LibraryNotAvailable, $"{path} cannot be read as a drawing library: {ex.Message}",
                "Ask the user to check the file. All other tools work without the library.", inner: ex);
        }
    }

    private static long Scalar(SqliteConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        return (long)c.ExecuteScalar()!;
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args) => Command(_db, sql, args);

    private static SqliteCommand Command(SqliteConnection db, string sql, (string Name, object? Value)[] args)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (name, value) in args) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }

    private static void Execute(SqliteConnection db, SqliteTransaction t, string sql, params (string Name, object? Value)[] args)
    {
        using var c = Command(db, sql, args);
        c.Transaction = t;
        c.ExecuteNonQuery();
    }

    private static string Time(DateTime t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTime Time(string t) => DateTime.Parse(t, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public void Dispose() => _db.Dispose();
}
