using Microsoft.EntityFrameworkCore;
using Xunit;

namespace NovaCore.Api.Tests.Databases;

/// <summary>
/// The write guard on what a tenant's row owns (<see cref="Checklist"/>): a save that changes only an owned entity is a
/// change of the owner's row. Part of <see cref="TenancyScenarios{TFixture}"/>, whose classes run these too, on the same
/// database.
/// </summary>
public abstract class TenantOwnedEntityScenarios<TFixture>(TFixture fixture) : IClassFixture<TFixture>
    where TFixture : TenancyFixture
{
    protected TFixture Fixture { get; } = fixture;

    [Theory]
    [MemberData(nameof(ChecklistChanges.All), MemberType = typeof(ChecklistChanges))]
    public async Task Changing_only_an_owned_entity_of_another_tenants_row_is_refused(string change, string _)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await Fixture.InScopeAsync(theirs, ChecklistChanges.AddAsync);

        // Read across tenants: the checklist's own entry stays unchanged, only what it owns is written.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(mine, notes => ChecklistChanges.SaveAsync(notes, theirs, change)));

        Assert.Contains($"{nameof(TravelChecklist)} would change a row of another tenant", error.Message, StringComparison.Ordinal);
        Assert.Equal(ChecklistChanges.Unchanged, await StoredChecklistAsync(theirs));
    }

    [Theory]
    [MemberData(nameof(ChecklistChanges.All), MemberType = typeof(ChecklistChanges))]
    public async Task Changing_only_an_owned_entity_without_a_tenant_is_refused(string change, string _)
    {
        var theirs = Guid.NewGuid();
        await Fixture.InScopeAsync(theirs, ChecklistChanges.AddAsync);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(tenant: null, notes => ChecklistChanges.SaveAsync(notes, theirs, change)));

        Assert.Contains($"{nameof(TravelChecklist)} needs a tenant", error.Message, StringComparison.Ordinal);
        Assert.Equal(ChecklistChanges.Unchanged, await StoredChecklistAsync(theirs));
    }

    [Theory]
    [MemberData(nameof(ChecklistChanges.All), MemberType = typeof(ChecklistChanges))]
    public async Task Changing_only_an_owned_entity_of_the_scopes_own_row_is_saved(string change, string expected)
    {
        var mine = Guid.NewGuid();
        await Fixture.InScopeAsync(mine, ChecklistChanges.AddAsync);

        await Fixture.InScopeAsync(mine, notes => ChecklistChanges.SaveAsync(notes, mine, change));

        Assert.Equal(expected, await StoredChecklistAsync(mine));
    }

    [Fact]
    public async Task Moving_an_owned_entity_from_another_tenants_row_to_the_scopes_own_is_refused()
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await Fixture.InScopeAsync(mine, ChecklistChanges.AddAsync);
        await Fixture.InScopeAsync(theirs, ChecklistChanges.AddAsync);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(mine, async notes =>
        {
            var from = await ChecklistChanges.ReadAsync(notes, theirs);
            var to = await ChecklistChanges.ReadAsync(notes, mine);
            var item = from.Items[0];
            from.Items.Remove(item);
            to.Items.Add(item);
            return await notes.SaveChangesAsync(TestContext.Current.CancellationToken);
        }));

        Assert.Equal(ChecklistChanges.Unchanged, await StoredChecklistAsync(theirs));
    }

    [Theory]
    [MemberData(nameof(ChecklistChanges.All), MemberType = typeof(ChecklistChanges))]
    public async Task A_detached_copy_that_claims_another_tenants_row_changes_nothing_it_owns(string change, string _)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await Fixture.InScopeAsync(theirs, ChecklistChanges.AddAsync);

        // Their checklist by its key, under the scope's tenant: the guard sees a row of its own.
        var copy = await DetachedChecklistAsync(theirs);
        copy.TenantId = mine;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Fixture.InScopeAsync(mine, notes => ChecklistChanges.SaveDetachedAsync(notes, copy, change)));

        Assert.Equal(ChecklistChanges.Unchanged, await StoredChecklistAsync(theirs));
    }

    [Theory]
    [InlineData("change an item")]
    [InlineData("remove an item")]
    [InlineData("change a nested item")]
    [InlineData("add a nested item")]
    [InlineData("remove a nested item")]
    public async Task A_detached_copy_of_the_scopes_own_row_cant_change_another_tenants_item(string change)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await Fixture.InScopeAsync(mine, ChecklistChanges.AddAsync);
        await Fixture.InScopeAsync(theirs, ChecklistChanges.AddAsync);

        // The checklist is the scope's own; the item in it is theirs, by its key.
        var copy = await DetachedChecklistAsync(mine);
        copy.Items[0] = (await DetachedChecklistAsync(theirs)).Items[0];
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Fixture.InScopeAsync(mine, notes => ChecklistChanges.SaveDetachedAsync(notes, copy, change)));

        Assert.Equal(ChecklistChanges.Unchanged, await StoredChecklistAsync(theirs));
        Assert.Equal(ChecklistChanges.Unchanged, await StoredChecklistAsync(mine));
    }

    [Theory]
    [MemberData(nameof(ChecklistChanges.All), MemberType = typeof(ChecklistChanges))]
    public async Task A_detached_copy_of_the_scopes_own_row_is_saved(string change, string expected)
    {
        var mine = Guid.NewGuid();
        await Fixture.InScopeAsync(mine, ChecklistChanges.AddAsync);

        var copy = await DetachedChecklistAsync(mine);
        await Fixture.InScopeAsync(mine, notes => ChecklistChanges.SaveDetachedAsync(notes, copy, change));

        Assert.Equal(expected, await StoredChecklistAsync(mine));
    }

    // Its context is gone when it is returned.
    private Task<TravelChecklist> DetachedChecklistAsync(Guid owner) =>
        Fixture.InScopeAsync(tenant: null, notes => ChecklistChanges.ReadAsync(notes, owner));

    // Read across tenants, in a scope of none.
    private Task<string> StoredChecklistAsync(Guid owner) =>
        Fixture.InScopeAsync(tenant: null, notes => ChecklistChanges.DescribeAsync(notes, owner));
}
