using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NovaCore.Modules.Payments.Domain;

namespace NovaCore.Modules.Payments.Infrastructure;

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    /// <summary>The largest value the amount's <c>decimal(18,2)</c> column holds; <c>CreatePayment</c> refuses a larger one.</summary>
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("payments");
        builder.HasKey(p => p.Id);

        builder.Property(p => p.OwnerId).HasMaxLength(256).IsRequired();
        builder.Property(p => p.ProductName).HasMaxLength(200).IsRequired();
        builder.Property(p => p.UnitPrice).HasPrecision(18, 2);
        builder.Property(p => p.Amount).HasPrecision(18, 2);

        // Persist the status as readable text rather than an opaque integer.
        builder.Property(p => p.Status)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(p => p.CreatedBy).HasMaxLength(256);
        builder.Property(p => p.ModifiedBy).HasMaxLength(256);

        // The list a caller sees: their own payments, newest first.
        builder.HasIndex(p => new { p.OwnerId, p.CreatedAtUtc });
        builder.HasIndex(p => p.ProductId);
        builder.HasIndex(p => p.Status);

        builder.Ignore(p => p.DomainEvents);
    }
}
