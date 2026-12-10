using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HomeCom.Cli.Storage;

internal sealed class LocalDatabase(DbContextOptions<LocalDatabase> options) : DbContext(options)
{
    internal DbSet<Credential> Credentials => Set<Credential>();
    internal DbSet<PendingLogin> PendingLogins => Set<PendingLogin>();
    internal DbSet<KeyCleanup> KeyCleanups => Set<KeyCleanup>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Credential>().Property(x => x.Id).ValueGeneratedNever();
        model.Entity<PendingLogin>().Property(x => x.Id).ValueGeneratedNever();
    }
}

internal enum KeyProvider
{
    Native = 0,
    External = 1,
    File = 2,
}

internal sealed class KeyCleanup
{
    public int Id { get; set; }
    public KeyProvider KeyProvider { get; set; }
    public string? FileKeyLocation { get; set; }
}

internal sealed class Credential
{
    public int Id { get; set; } = 1;
    public required byte[] EncryptedTokens { get; set; }
    public bool RefreshPending { get; set; }
    public KeyProvider KeyProvider { get; set; }
    public string? FileKeyLocation { get; set; }
}

internal sealed class PendingLogin
{
    public int Id { get; set; } = 1;
    public required byte[] EncryptedSession { get; set; }
    public KeyProvider KeyProvider { get; set; }
    public string? FileKeyLocation { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

internal sealed class LocalDatabaseFactory : IDesignTimeDbContextFactory<LocalDatabase>
{
    public LocalDatabase CreateDbContext(string[] args) =>
        new(
            new DbContextOptionsBuilder<LocalDatabase>().UseSqlite("Data Source=homecom.db").Options
        );
}
