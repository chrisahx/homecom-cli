using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HomeCom.Cli.Storage;

internal sealed class LocalDatabase(DbContextOptions<LocalDatabase> options) : DbContext(options)
{
    internal DbSet<Credential> Credentials => Set<Credential>();
    internal DbSet<PendingLogin> PendingLogins => Set<PendingLogin>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Credential>().Property(x => x.Id).ValueGeneratedNever();
        model.Entity<PendingLogin>().Property(x => x.Id).ValueGeneratedNever();
    }
}

internal sealed class Credential
{
    public int Id { get; set; } = 1;
    public required byte[] EncryptedTokens { get; set; }
    public bool RefreshPending { get; set; }
    public bool ExternalKey { get; set; }
}

internal sealed class PendingLogin
{
    public int Id { get; set; } = 1;
    public required byte[] EncryptedSession { get; set; }
    public bool ExternalKey { get; set; }
}

internal sealed class LocalDatabaseFactory : IDesignTimeDbContextFactory<LocalDatabase>
{
    public LocalDatabase CreateDbContext(string[] args) =>
        new(
            new DbContextOptionsBuilder<LocalDatabase>().UseSqlite("Data Source=homecom.db").Options
        );
}
