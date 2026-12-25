using Microsoft.Data.Sqlite;
using System.Net;
using System.Security.Cryptography;

namespace Qinghe.Core;

public sealed record Device(string Id, string Alias, string ShortPin, long ApprovedAt, long? LastSeen, long? RevokedAt)
{
    public bool Active => RevokedAt == null;
}
public sealed record PendingRequest(string Request, string Number, string ShortPin, long Created, long ExpiresAt);
internal sealed record Decision(string Status, string? DeviceId = null, PendingRequest? Pending = null);
internal enum Authorization { Invalid, Active, Revoked }

/// <summary>One connection, serialized short transactions. No ledger data enters this class.</summary>
public sealed class DeviceRepository : IDisposable
{
    private readonly object _sync = new();
    private readonly SqliteConnection _db;
    private readonly string _pin;
    private readonly Func<long> _now;
    public DeviceRepository(string filename, string pin) : this(filename, pin, () => Protocol.Now) { }
    internal DeviceRepository(string filename, string pin, Func<long> now)
    {
        _pin = pin;
        _now = now;
        _db = new(new SqliteConnectionStringBuilder { DataSource = filename, Pooling = false,
            ForeignKeys = true, DefaultTimeout = 3 }.ToString());
        _db.Open();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            PRAGMA secure_delete=ON;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS device (
                device_id TEXT PRIMARY KEY, public_spki BLOB NOT NULL UNIQUE,
                alias TEXT NOT NULL, scope TEXT NOT NULL CHECK(scope='ledger.read'),
                approved_at INTEGER NOT NULL, last_seen INTEGER, revoked_at INTEGER
            );
            CREATE TABLE IF NOT EXISTS invite (
                id_hash BLOB PRIMARY KEY, computer_pin TEXT NOT NULL, expires_at INTEGER NOT NULL,
                state TEXT NOT NULL, consumed_request TEXT
            );
            CREATE TABLE IF NOT EXISTS approval (
                request_id TEXT PRIMARY KEY, invite_hash BLOB NOT NULL REFERENCES invite(id_hash),
                public_spki BLOB NOT NULL, scope TEXT NOT NULL CHECK(scope='ledger.read'),
                status TEXT NOT NULL, device_id TEXT REFERENCES device(device_id),
                created_at INTEGER NOT NULL, decided_at INTEGER
            );
            CREATE INDEX IF NOT EXISTS approval_status ON approval(status);
            CREATE INDEX IF NOT EXISTS invite_state ON invite(state);
            """;
        cmd.ExecuteNonQuery();
        Run(tx =>
        {
            Expire(tx,true);
            Exec(tx,"""
                UPDATE device SET revoked_at=$0 WHERE revoked_at IS NULL AND device_id IN
                (SELECT a.device_id FROM approval a JOIN invite i ON i.id_hash=a.invite_hash WHERE i.computer_pin<>$1)
                """,_now(), _pin);
            return 0;
        });
    }

    private T Run<T>(Func<SqliteTransaction,T> fn)
    {
        lock (_sync)
        {
            using var tx = _db.BeginTransaction();
            var result = fn(tx);
            tx.Commit();
            return result;
        }
    }

    private SqliteCommand Cmd(SqliteTransaction tx, string sql, params object[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        for (int i=0; i<args.Length; i++) cmd.Parameters.AddWithValue("$"+i, args[i]);
        return cmd;
    }
    private int Exec(SqliteTransaction tx, string sql, params object[] args)
    {
        using var cmd = Cmd(tx,sql,args);
        return cmd.ExecuteNonQuery();
    }
    private object? Scalar(SqliteTransaction tx, string sql, params object[] args)
    {
        using var cmd = Cmd(tx,sql,args);
        return cmd.ExecuteScalar();
    }

    private void Expire(SqliteTransaction tx, bool all = false)
    {
        var now = _now();
        Exec(tx, "UPDATE invite SET state='expired' WHERE state='open' AND expires_at<=$0",
            all ? long.MaxValue : now);
        Exec(tx, """
            UPDATE approval SET status='expired',decided_at=$0
            WHERE status='pending' AND invite_hash IN (SELECT id_hash FROM invite WHERE state<>'open')
            """, now);
    }

    internal Invitation Invite(string label, IPAddress ip) => Run(tx =>
    {
        Expire(tx,true);
        var id = Protocol.Token(16);
        var end = _now()+120_000;
        var invite = Protocol.MakeInvite(label,ip,_pin,id,end);
        Exec(tx,"INSERT INTO invite VALUES($0,$1,$2,'open',NULL)",Protocol.Digest(id),_pin,end);
        Exec(tx,"DELETE FROM invite WHERE state='expired' AND id_hash NOT IN (SELECT invite_hash FROM approval)");
        return invite;
    });
    internal void CancelInvites() => Run(tx => { Expire(tx,true); return 0; });

    internal Decision Register(Proof proof) => Run(tx =>
    {
        Expire(tx);
        var existing = Lookup(tx,proof);
        if (existing.Status != "unknown" || proof.Mode == "query") return existing;
        if (proof.Mode != "pair") throw new InvalidDataException();
        var digest = Protocol.Digest(proof.Invite);
        if (Scalar(tx,"SELECT expires_at FROM invite WHERE id_hash=$0 AND computer_pin=$1 AND state='open'",
            digest,_pin) is not long end || end <= _now()) return new Decision("expired");
        if (Scalar(tx,"SELECT 1 FROM approval WHERE invite_hash=$0 AND status='pending'",digest) != null ||
            Scalar(tx,"SELECT 1 FROM device WHERE public_spki=$0",proof.PublicKey) != null)
            return new Decision("refused");
        var created = _now();
        Exec(tx,"""
            INSERT INTO approval(request_id,invite_hash,public_spki,scope,status,created_at)
            VALUES($0,$1,$2,'ledger.read','pending',$3)
            """, proof.Request,digest,proof.PublicKey,created);
        return new Decision("pending", Pending: new(proof.Request, proof.Number, proof.ShortPin, created, end));
    });

    internal Decision Status(Proof proof) => Run(tx => { Expire(tx); return Lookup(tx,proof); });
    private Decision Lookup(SqliteTransaction tx, Proof proof)
    {
        using var cmd = Cmd(tx,"""
            SELECT a.status, a.public_spki, a.invite_hash, a.device_id, a.created_at, i.expires_at, d.revoked_at, d.public_spki
            FROM approval a JOIN invite i ON i.id_hash=a.invite_hash LEFT JOIN device d ON a.device_id=d.device_id
            WHERE a.request_id=$0 AND a.scope='ledger.read' AND i.computer_pin=$1
            """,proof.Request,_pin);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return new("unknown");
        if (!CryptographicOperations.FixedTimeEquals(reader.GetFieldValue<byte[]>(1),proof.PublicKey) ||
            proof.Mode == "pair" && !CryptographicOperations.FixedTimeEquals(
                reader.GetFieldValue<byte[]>(2),Protocol.Digest(proof.Invite))) return new("refused");
        return reader.GetString(0) switch
        {
            "approved" when reader.IsDBNull(6) && !reader.IsDBNull(7) &&
                CryptographicOperations.FixedTimeEquals(reader.GetFieldValue<byte[]>(7),proof.PublicKey) =>
                    new("approved",reader.GetString(3)),
            "pending" => new("pending",Pending:new(proof.Request,proof.Number,proof.ShortPin,reader.GetInt64(4),reader.GetInt64(5))),
            "expired" => new("expired"),
            _ => new("refused")
        };
    }

    internal Decision Decide(string request, string? alias) => Run(tx =>
    {
        Expire(tx);
        var now = _now();
        using var cmd = Cmd(tx,"""
            SELECT a.public_spki, i.id_hash
            FROM approval a JOIN invite i ON a.invite_hash=i.id_hash
            WHERE a.request_id=$0 AND a.status='pending' AND a.scope='ledger.read' AND i.state='open'
            AND i.consumed_request IS NULL AND i.computer_pin=$1 AND i.expires_at>$2
            """, request,_pin,now);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return new Decision("expired");
        var key = reader.GetFieldValue<byte[]>(0);
        var hash = reader.GetFieldValue<byte[]>(1);
        reader.Close();
        if (alias == null)
        {
            Exec(tx,"UPDATE approval SET status='refused',decided_at=$0 WHERE request_id=$1",now,request);
            Exec(tx,"UPDATE invite SET state='refused',consumed_request=$0 WHERE id_hash=$1",request,hash);
            return new Decision("refused");
        }
        alias = SafeAlias(alias);
        var id = Protocol.Token(16);
        Exec(tx,"INSERT INTO device VALUES($0,$1,$2,'ledger.read',$3,NULL,NULL)",id,key,alias,now);
        if (Exec(tx,"UPDATE invite SET state='consumed',consumed_request=$0 WHERE id_hash=$1 AND state='open'",request,hash) != 1 ||
            Exec(tx,"UPDATE approval SET status='approved',device_id=$0,decided_at=$1 WHERE request_id=$2 AND status='pending'",
                id,now,request) != 1) throw new InvalidOperationException();
        return new Decision("approved",id);
    });

    private static string SafeAlias(string alias)
    {
        alias = alias.Trim();
        if (alias.Length is 0 or > 32 || alias.Any(char.IsControl)) throw new ArgumentException();
        return alias;
    }
    public bool Rename(string deviceId, string alias) => Run(tx =>
        Exec(tx,"UPDATE device SET alias=$0 WHERE device_id=$1 AND revoked_at IS NULL",SafeAlias(alias),deviceId) == 1);
    internal bool Revoke(string deviceId) => Run(tx =>
        Exec(tx,"UPDATE device SET revoked_at=$0 WHERE device_id=$1 AND revoked_at IS NULL",_now(),deviceId) == 1);
    internal bool Seen(string id) => Run(tx =>
        Exec(tx,"UPDATE device SET last_seen=$0 WHERE device_id=$1 AND revoked_at IS NULL AND scope='ledger.read'",_now(),id) == 1);
    internal Authorization Check(Proof proof)
    {
        lock (_sync)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT public_spki,revoked_at FROM device WHERE device_id=$id AND scope='ledger.read'";
            cmd.Parameters.AddWithValue("$id",proof.Device);
            using var r = cmd.ExecuteReader();
            if (proof.Mode!="session" || !r.Read() ||
                !CryptographicOperations.FixedTimeEquals(r.GetFieldValue<byte[]>(0),proof.PublicKey)) return Authorization.Invalid;
            return r.IsDBNull(1) ? Authorization.Active : Authorization.Revoked;
        }
    }

    public IReadOnlyList<Device> Devices()
    {
        lock (_sync)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT device_id,alias,public_spki,approved_at,last_seen,revoked_at
                FROM device ORDER BY revoked_at IS NOT NULL,coalesce(last_seen,approved_at) DESC
                """;
            using var r = cmd.ExecuteReader();
            var devices = new List<Device>();
            while (r.Read()) devices.Add(new(r.GetString(0),r.GetString(1),
                Protocol.Group(Protocol.Hash(r.GetFieldValue<byte[]>(2)),16),r.GetInt64(3),
                r.IsDBNull(4)?null:r.GetInt64(4),r.IsDBNull(5)?null:r.GetInt64(5)));
            return devices;
        }
    }
    public void Dispose() { lock (_sync) _db.Dispose(); }
}
