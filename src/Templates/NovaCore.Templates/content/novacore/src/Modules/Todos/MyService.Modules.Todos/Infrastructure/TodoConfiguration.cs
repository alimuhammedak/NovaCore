using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MyService.Modules.Todos.Domain;

namespace MyService.Modules.Todos.Infrastructure;

internal sealed class TodoConfiguration : IEntityTypeConfiguration<Todo>
{
    public void Configure(EntityTypeBuilder<Todo> builder)
    {
        builder.ToTable("items");
        builder.HasKey(t => t.Id);

        builder.Property(t => t.Title).HasMaxLength(200).IsRequired();

        // A concurrency token: an update or delete of a todo whose IsCompleted changed after it was read fails
        // (DbUpdateConcurrencyException), so of two requests that complete it at once only one succeeds. It is a column
        // the entity sets itself, so every database provider supports it.
        builder.Property(t => t.IsCompleted).IsConcurrencyToken();
        builder.Property(t => t.CreatedBy).HasMaxLength(256);
        builder.Property(t => t.ModifiedBy).HasMaxLength(256);

#if (multitenancy)
        // Every query filters on the tenant, and the list is ordered by title within it.
        builder.HasIndex(t => new { t.TenantId, t.Title });
#else
        // The list is ordered by title.
        builder.HasIndex(t => t.Title);
#endif

        // The event buffer isn't a column: saving writes the events to the module's outbox table.
        builder.Ignore(t => t.DomainEvents);
    }
}
