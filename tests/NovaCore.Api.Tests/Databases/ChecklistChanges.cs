using Microsoft.EntityFrameworkCore;
using NovaCore.EntityFrameworkCore.MultiTenancy;
using Xunit;

namespace NovaCore.Api.Tests.Databases;

/// <summary>
/// Saves that change only what a <see cref="Checklist"/> owns, so its own entry stays unchanged: each kind of owned entity
/// changed, added and removed. The checklist is read across tenants, as a scope of another tenant or of none gets one.
/// </summary>
internal static class ChecklistChanges
{
    /// <summary>The checklist <see cref="AddAsync"/> stores, as <see cref="DescribeAsync"/> shows it.</summary>
    public const string Unchanged = "Izmir (hall) | north | pack: list, buy; lock:";

    /// <summary>Each change <see cref="SaveAsync"/> knows, with the checklist it leaves.</summary>
    public static TheoryData<string, string> All => new()
    {
        { "change one", "Ankara (hall) | north | pack: list, buy; lock:" },
        { "replace one", "Ankara () | north | pack: list, buy; lock:" },
        { "remove one", "nowhere | north | pack: list, buy; lock:" },
        { "change a nested one", "Izmir (attic) | north | pack: list, buy; lock:" },
        { "remove a nested one", "Izmir () | north | pack: list, buy; lock:" },
        { "change a derived type's one", "Izmir (hall) | south | pack: list, buy; lock:" },
        { "change an item", "Izmir (hall) | north | unpack: list, buy; lock:" },
        { "add an item", "Izmir (hall) | north | pack: list, buy; lock:; leave:" },
        { "remove an item", "Izmir (hall) | north | lock:" },
        { "change a nested item", "Izmir (hall) | north | pack: tick, buy; lock:" },
        { "add a nested item", "Izmir (hall) | north | pack: list, buy, seal; lock:" },
        { "remove a nested item", "Izmir (hall) | north | pack: buy; lock:" }
    };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Stores a checklist of the scope's tenant.</summary>
    public static async Task<int> AddAsync(NotesDbContext notes)
    {
        var pack = new ChecklistItem { Text = "pack", Steps = { new ChecklistStep { Text = "list" } } };
        var checklist = new TravelChecklist
        {
            Place = new ChecklistPlace { City = "Izmir", Room = new ChecklistRoom { Name = "hall" } },
            Route = new ChecklistRoute { Name = "north" },
            Items = { pack }
        };
        notes.Checklists.Add(checklist);
        await notes.SaveChangesAsync(Cancellation);

        // One at a time: the database numbers the rows of one save in an order of its own.
        pack.Steps.Add(new ChecklistStep { Text = "buy" });
        checklist.Items.Add(new ChecklistItem { Text = "lock" });
        return await notes.SaveChangesAsync(Cancellation);
    }

    /// <summary>Saves <paramref name="change"/>, one of <see cref="All"/>, to the checklist of <paramref name="owner"/>.</summary>
    public static async Task<int> SaveAsync(NotesDbContext notes, Guid owner, string change)
    {
        Apply(await ReadAsync(notes, owner), change);
        return await notes.SaveChangesAsync(Cancellation);
    }

    /// <summary>
    /// Saves <paramref name="change"/>, one of <see cref="All"/>, to <paramref name="copy"/>, a checklist another context
    /// read: attached first, so only what the change touches is written.
    /// </summary>
    public static async Task<int> SaveDetachedAsync(NotesDbContext notes, TravelChecklist copy, string change)
    {
        notes.Attach(copy);
        Apply(copy, change);
        return await notes.SaveChangesAsync(Cancellation);
    }

    private static void Apply(TravelChecklist checklist, string change)
    {
        var pack = checklist.Items[0];
        switch (change)
        {
            case "change one": checklist.Place!.City = "Ankara"; break;
            case "replace one": checklist.Place = new ChecklistPlace { City = "Ankara" }; break;
            case "remove one": checklist.Place = null; break;
            case "change a nested one": checklist.Place!.Room!.Name = "attic"; break;
            case "remove a nested one": checklist.Place!.Room = null; break;
            case "change a derived type's one": checklist.Route!.Name = "south"; break;
            case "change an item": pack.Text = "unpack"; break;
            case "add an item": checklist.Items.Add(new ChecklistItem { Text = "leave" }); break;
            case "remove an item": checklist.Items.Remove(pack); break;
            case "change a nested item": pack.Steps[0].Text = "tick"; break;
            case "add a nested item": pack.Steps.Add(new ChecklistStep { Text = "seal" }); break;
            case "remove a nested item": pack.Steps.RemoveAt(0); break;
            default: throw new ArgumentOutOfRangeException(nameof(change), change, "Not one of the known changes.");
        }
    }

    /// <summary>The checklist of <paramref name="owner"/>, whatever the scope's tenant.</summary>
    public static Task<TravelChecklist> ReadAsync(NotesDbContext notes, Guid owner) =>
        notes.Checklists.IgnoreQueryFilters([TenantQueryFilter.Name]).OfType<TravelChecklist>()
            .SingleAsync(checklist => checklist.TenantId == owner, Cancellation);

    /// <summary>The stored checklist of <paramref name="owner"/>: "city (room) | route | item: step, step; item:".</summary>
    public static async Task<string> DescribeAsync(NotesDbContext notes, Guid owner)
    {
        var checklist = await ReadAsync(notes, owner);
        var place = checklist.Place is { } found ? $"{found.City} ({found.Room?.Name})" : "nowhere";
        var items = checklist.Items.OrderBy(item => item.Id).Select(item =>
            $"{item.Text}: {string.Join(", ", item.Steps.OrderBy(step => step.Id).Select(step => step.Text))}".TrimEnd());
        return $"{place} | {checklist.Route?.Name} | {string.Join("; ", items)}";
    }
}
