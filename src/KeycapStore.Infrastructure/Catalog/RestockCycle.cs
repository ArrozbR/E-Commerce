using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeycapStore.Infrastructure.Catalog;

public sealed class RestockCycle
{
    public RestockCycle(int number, DateTimeOffset ranAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number);

        Number = number;
        RanAt = ranAt;
    }

    public int Number { get; private set; }

    public DateTimeOffset RanAt { get; private set; }
}

internal sealed class RestockCycleConfiguration : IEntityTypeConfiguration<RestockCycle>
{
    public void Configure(EntityTypeBuilder<RestockCycle> builder)
    {
        builder.ToTable("restock_cycles");
        builder.HasKey(c => c.Number);
        builder.Property(c => c.Number).ValueGeneratedNever();
    }
}
