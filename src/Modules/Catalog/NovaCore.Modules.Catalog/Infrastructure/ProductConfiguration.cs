using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NovaCore.Modules.Catalog.Domain;

namespace NovaCore.Modules.Catalog.Infrastructure;

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    /// <summary>The price column's <c>decimal(18,2)</c>; the requests validate against it (<see cref="DecimalColumnAttribute"/>).</summary>
    public const int PricePrecision = 18;

    /// <inheritdoc cref="PricePrecision"/>
    public const int PriceScale = 2;

    /// <summary>
    /// A text without a NUL, which PostgreSQL can't store; the requests validate against it. The OpenAPI document shows the
    /// pattern.
    /// </summary>
    public const string TextPattern = @"^[^\u0000]*$";

    /// <summary>
    /// <see cref="TextPattern"/> with a character that isn't whitespace: a property's own pattern takes the place of the one
    /// the document shows for <c>[Required]</c>, so it states that rule too.
    /// </summary>
    public const string RequiredTextPattern = @"^[\s\u0085]*[^\s\u0000\u0085][^\u0000]*$";

    /// <summary>What a request that breaks <see cref="TextPattern"/> is told.</summary>
    public const string TextError = "The field {0} must not contain a NUL character.";

    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("products");
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Name).HasMaxLength(200).IsRequired();
        builder.Property(p => p.Description).HasMaxLength(2000);
        builder.Property(p => p.Price).HasPrecision(PricePrecision, PriceScale);

        // Stock is the concurrency token: any update or delete of a product whose stock changed after it was read fails
        // (DbUpdateConcurrencyException) instead of undoing a sale or selling the same unit twice. Concurrent changes to
        // other columns alone don't conflict. Application-managed, so it works on SQLite too (docs/plan/RESEARCH.md R-075).
        builder.Property(p => p.Stock).IsConcurrencyToken();
        builder.Property(p => p.CreatedBy).HasMaxLength(256);
        builder.Property(p => p.ModifiedBy).HasMaxLength(256);

        builder.HasIndex(p => p.Name);
        builder.HasIndex(p => p.IsActive);

        // The event buffer isn't a column: saving writes the events to the module's outbox table (OutboxInterceptor).
        builder.Ignore(p => p.DomainEvents);
    }
}
