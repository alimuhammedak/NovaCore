using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NovaCore.Abstractions.MultiTenancy;
using NovaCore.Abstractions.Results;
using NovaCore.EntityFrameworkCore.MultiTenancy;
using NovaCore.MultiTenancy;
using Xunit;

namespace NovaCore.Api.Tests.Databases;

/// <summary>
/// Tenant isolation, the same on every provider: a scope reads and writes only its tenant's rows, and none without a
/// tenant (docs/plan/PLAN.md F7b.3, DECISIONS D-076 (5), (6)); a request works in the tenant it names only when the caller
/// is a member of it and it is active (F7b.2, D-076 (3)), and holds there what its roles there grant, per tenant (F7b.4,
/// D-076 (7)); an event's handler works in the tenant that saved the event, in the trace of the request that saved it
/// (F7b.5, D-076 (8)); a tenant is suspended or closed and reopened, and a closed one's data is deleted (F7b.6,
/// D-076 (9)); the directory lists a tenant's members and a person's memberships, and renames a tenant (F11.1, D-111 (1)).
/// Every test works with tenants and subjects of its own, so the tests of a class share one database.
/// </summary>
public abstract class TenancyScenarios<TFixture>(TFixture fixture) : TenantOwnedEntityScenarios<TFixture>(fixture)
    where TFixture : TenancyFixture
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_scope_reads_only_its_tenants_rows()
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await AddNoteAsync(mine, "mine");
        await AddNoteAsync(theirs, "theirs");

        Assert.Equal(["mine"], await TextsAsync(mine));
        Assert.Equal(["theirs"], await TextsAsync(theirs));
    }

    [Fact]
    public async Task A_scope_without_a_tenant_reads_no_row()
    {
        await AddNoteAsync(Guid.NewGuid(), "someone's");

        Assert.Empty(await TextsAsync(tenant: null));
    }

    [Fact]
    public async Task A_row_without_a_tenant_is_read_by_no_scope()
    {
        // As a row saved before its table had tenants: a migration fills a new TenantId column with the empty Guid.
        var text = $"legacy {Guid.NewGuid()}";
        await AddNoteAsync(Guid.NewGuid(), text);
        await Fixture.InScopeAsync(tenant: null, notes => notes.Notes
            .IgnoreQueryFilters([TenantQueryFilter.Name])
            .Where(note => note.Text == text)
            .ExecuteUpdateAsync(set => set.SetProperty(note => note.TenantId, Guid.Empty), Cancellation));

        Assert.Empty(await TextsAsync(tenant: null));
        Assert.Empty(await TextsAsync(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_row_gets_the_scopes_tenant(bool synchronous)
    {
        var tenant = Guid.NewGuid();

        var id = await AddNoteAsync(tenant, "mine", synchronous: synchronous);

        Assert.Equal(tenant, await Fixture.InScopeAsync(tenant, notes => notes.Notes.Where(n => n.Id == id)
            .Select(n => n.TenantId).SingleAsync(Cancellation)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_row_without_a_tenant_is_refused(bool synchronous)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => AddNoteAsync(tenant: null, "nobody's", synchronous: synchronous));

        Assert.Contains("needs a tenant", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_row_of_another_tenant_is_refused(bool synchronous)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(mine, notes =>
        {
            notes.Notes.Add(new Note("planted") { TenantId = theirs });
            return SaveAsync(notes, synchronous);
        }));

        Assert.Contains("another tenant", error.Message, StringComparison.Ordinal);
        Assert.Empty(await TextsAsync(theirs));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moving_a_row_to_another_tenant_is_refused(bool synchronous)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        var id = await AddNoteAsync(mine, "mine");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(mine, async notes =>
        {
            var note = await notes.Notes.SingleAsync(n => n.Id == id, Cancellation);
            note.TenantId = theirs;
            return await SaveAsync(notes, synchronous);
        }));

        Assert.Equal(["mine"], await TextsAsync(mine));
        Assert.Empty(await TextsAsync(theirs));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changing_or_deleting_another_tenants_row_is_refused(bool synchronous)
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        var id = await AddNoteAsync(theirs, "theirs");

        // The filter keeps the row out of a query, so the change comes from an entity attached by hand.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(mine, notes =>
        {
            notes.Notes.Attach(new Note(id, "overwritten") { TenantId = theirs }).Property(n => n.Text).IsModified = true;
            return SaveAsync(notes, synchronous);
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(mine, notes =>
        {
            notes.Notes.Remove(new Note(id, "theirs") { TenantId = theirs });
            return SaveAsync(notes, synchronous);
        }));

        Assert.Equal(["theirs"], await TextsAsync(theirs));
    }

    [Fact]
    public async Task Another_tenants_row_reached_through_its_id_with_this_tenant_on_the_copy_is_left_alone()
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        var id = await AddNoteAsync(theirs, "theirs");

        // A detached copy that names the row by its id and claims this scope's tenant passes every check on the copy: the
        // database's write must still find the row in this tenant only.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Fixture.InScopeAsync(mine, notes =>
        {
            notes.Notes.Attach(new Note(id, "overwritten") { TenantId = mine }).Property(n => n.Text).IsModified = true;
            return notes.SaveChangesAsync(Cancellation);
        }));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Fixture.InScopeAsync(mine, notes =>
        {
            notes.Notes.Remove(new Note(id, "theirs") { TenantId = mine });
            return notes.SaveChangesAsync(Cancellation);
        }));

        Assert.Equal(["theirs"], await TextsAsync(theirs));
    }

    [Fact]
    public async Task Turning_another_filter_off_by_its_name_keeps_the_tenant_filter()
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await AddNoteAsync(mine, "mine, archived", archived: true);
        await AddNoteAsync(theirs, "theirs, archived", archived: true);

        var texts = await Fixture.InScopeAsync(mine, notes => notes.Notes
            .IgnoreQueryFilters([NotesDbContext.Unarchived])
            .Select(n => n.Text)
            .ToListAsync(Cancellation));

        Assert.Equal(["mine, archived"], texts);
    }

    [Fact]
    public async Task Turning_every_filter_off_at_once_is_refused()
    {
        var tenant = Guid.NewGuid();
        await AddNoteAsync(tenant, "mine");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Fixture.InScopeAsync(tenant,
            notes => notes.Notes.IgnoreQueryFilters().ToListAsync(Cancellation)));

        Assert.Contains(nameof(TenantQueryFilter.Name), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_across_tenants_turns_the_tenant_filter_off_by_its_name()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await AddNoteAsync(first, "first");
        await AddNoteAsync(second, "second");

        var tenants = await Fixture.InScopeAsync(tenant: null, notes => notes.Notes
            .IgnoreQueryFilters([TenantQueryFilter.Name])
            .Where(n => n.TenantId == first || n.TenantId == second)
            .Select(n => n.TenantId)
            .ToListAsync(Cancellation));

        Assert.Equal(new[] { first, second }.Order(), tenants.Order());
    }

    // After a concurrency conflict an endpoint tells "deleted since it was read" (404) from "changed" (409) by querying the
    // row by its key with the filters on, as src/Modules/CLAUDE.md says. The entry's GetDatabaseValuesAsync() can't: EF Core
    // reads the values with every filter off, which TenantQueryGuard refuses on a context of tenant entities.
    [Fact]
    public async Task After_a_conflict_a_row_deleted_since_it_was_read_is_found_gone_by_a_query_with_the_tenant_filter_on()
    {
        var tenant = Guid.NewGuid();
        var (kept, deleted) = (await AddNoteAsync(tenant, "kept"), await AddNoteAsync(tenant, "deleted"));

        var stillThere = await Fixture.InScopeAsync(tenant, async notes =>
        {
            var deletedNote = await notes.Notes.SingleAsync(n => n.Id == deleted, Cancellation);
            await Fixture.InScopeAsync(tenant, other => other.Notes.Where(n => n.Id == deleted).ExecuteDeleteAsync(Cancellation));

            await Assert.ThrowsAsync<InvalidOperationException>(() => notes.Entry(deletedNote).GetDatabaseValuesAsync(Cancellation));
            return (await notes.Notes.AnyAsync(n => n.Id == kept, Cancellation),
                await notes.Notes.AnyAsync(n => n.Id == deleted, Cancellation));
        });

        Assert.Equal((true, false), stillThere);
    }

    [Fact]
    public async Task Bulk_updates_and_deletes_reach_only_the_scopes_tenant()
    {
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        await AddNoteAsync(mine, "mine");
        await AddNoteAsync(theirs, "theirs");

        await Fixture.InScopeAsync(mine, notes => notes.Notes.ExecuteUpdateAsync(
            set => set.SetProperty(n => n.Text, "updated"), Cancellation));
        Assert.Equal(["updated"], await TextsAsync(mine));
        Assert.Equal(["theirs"], await TextsAsync(theirs));

        await Fixture.InScopeAsync(mine, notes => notes.Notes.ExecuteDeleteAsync(Cancellation));
        Assert.Empty(await TextsAsync(mine));
        Assert.Equal(["theirs"], await TextsAsync(theirs));
    }

    [Fact]
    public async Task A_member_works_in_their_tenant()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        using var client = Fixture.ClientFor(alice);

        var created = await client.PostAsJsonAsync(NotesOf(tenant), new { text = "alice's" }, Cancellation);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(["alice's"], (await client.GetFromJsonAsync<string[]>(NotesOf(tenant), Cancellation))!);
    }

    [Fact]
    public async Task A_caller_who_is_not_a_member_gets_403_and_none_of_the_tenants_data()
    {
        var (alice, bob) = (Subject(), Subject());
        var bobs = await Fixture.AddTenantAsync(bob);
        await AddNoteAsync(bobs, "bob's");
        using var client = Fixture.ClientFor(alice);

        var response = await client.GetAsync(NotesOf(bobs), Cancellation);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("bob's", await response.Content.ReadAsStringAsync(Cancellation), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_tenant_in_the_path_with_a_valid_token_gives_no_access()
    {
        var (alice, bob) = (Subject(), Subject());
        await Fixture.AddTenantAsync(alice);
        var bobs = await Fixture.AddTenantAsync(bob);
        using var client = Fixture.ClientFor(alice);

        var write = await client.PostAsJsonAsync(NotesOf(bobs), new { text = "planted" }, Cancellation);

        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Empty(await TextsAsync(bobs));
    }

    [Fact]
    public async Task A_tenant_that_doesnt_exist_gets_the_same_403()
    {
        using var client = Fixture.ClientFor(Subject());

        var response = await client.GetAsync(NotesOf(Guid.NewGuid()), Cancellation);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_suspended_tenant_shows_no_data_even_after_a_cached_access()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        await AddNoteAsync(tenant, "alice's");
        using var client = Fixture.ClientFor(alice);
        Assert.Equal(["alice's"], (await client.GetFromJsonAsync<string[]>(NotesOf(tenant), Cancellation))!);

        await Fixture.InDirectoryAsync(async directory =>
            Assert.True((await directory.SuspendAsync(tenant, Cancellation)).IsSuccess));
        var response = await client.GetAsync(NotesOf(tenant), Cancellation);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("alice's", await response.Content.ReadAsStringAsync(Cancellation), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_anonymous_request_gets_no_tenant()
    {
        var tenant = await Fixture.AddTenantAsync(Subject());
        using var client = Fixture.Host.CreateClient();

        var response = await client.GetAsync(NotesOf(tenant), Cancellation);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_subject_holds_the_permissions_of_its_role_in_each_tenant_and_no_other()
    {
        var alice = Subject();
        var (writes, reads) = (await Fixture.AddTenantAsync(alice), await Fixture.AddTenantAsync());
        await AddMemberAsync(reads, alice, TenancyFixture.Reader);
        using var client = Fixture.ClientFor(alice);

        // Each tenant in turn, then the first again: a tenant's cached permissions never answer for another.
        Assert.Equal([NotesPermissions.Read, NotesPermissions.Write], await PermissionsAsync(client, writes));
        Assert.Equal([NotesPermissions.Read], await PermissionsAsync(client, reads));
        Assert.Equal([NotesPermissions.Read, NotesPermissions.Write], await PermissionsAsync(client, writes));

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(NotesOf(writes), new { text = "a" }, Cancellation)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(NotesOf(reads), new { text = "b" }, Cancellation)).StatusCode);
        Assert.Empty(await TextsAsync(reads));
    }

    [Fact]
    public async Task A_role_change_takes_effect_on_the_next_request()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        using var client = Fixture.ClientFor(alice);
        Assert.Equal([NotesPermissions.Read, NotesPermissions.Write], await PermissionsAsync(client, tenant));

        await AddMemberAsync(tenant, alice, TenancyFixture.Reader);

        Assert.Equal([NotesPermissions.Read], await PermissionsAsync(client, tenant));
    }

    [Fact]
    public async Task An_ended_membership_loses_the_tenant_on_the_next_request()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        await AddNoteAsync(tenant, "alice's");
        using var client = Fixture.ClientFor(alice);
        Assert.Equal(["alice's"], (await client.GetFromJsonAsync<string[]>(NotesOf(tenant), Cancellation))!);

        await Fixture.InDirectoryAsync(async directory =>
            Assert.True((await directory.RemoveMemberAsync(tenant, alice, Cancellation)).IsSuccess));
        var response = await client.GetAsync(NotesOf(tenant), Cancellation);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("alice's", await response.Content.ReadAsStringAsync(Cancellation), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ending_a_membership_that_is_already_gone_still_drops_the_cached_access()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        using var client = Fixture.ClientFor(alice);
        Assert.Equal([NotesPermissions.Read, NotesPermissions.Write], await PermissionsAsync(client, tenant));

        // As the first call's delete that committed without its caller learning of it: the call is then repeated.
        await DeleteMembershipRowAsync(tenant, alice);
        var repeated = await Fixture.InDirectoryAsync(directory => directory.RemoveMemberAsync(tenant, alice, Cancellation));
        var response = await client.GetAsync(NotesOf(tenant), Cancellation);

        Assert.Equal("tenant.member_not_found", repeated.Error.Code);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_membership_that_was_already_gone_when_ended_can_be_added_again_in_the_same_scope()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync();

        await Fixture.InDirectoryAsync(async directory =>
        {
            Assert.True((await directory.AddMemberAsync(tenant, alice, [TenancyFixture.Reader], Cancellation)).IsSuccess);
            await DeleteMembershipRowAsync(tenant, alice);
            Assert.Equal("tenant.member_not_found", (await directory.RemoveMemberAsync(tenant, alice, Cancellation)).Error.Code);
            Assert.True((await directory.AddMemberAsync(tenant, alice, [TenancyFixture.Reader], Cancellation)).IsSuccess);
        });

        Assert.Equal(alice, Assert.Single(await MembersAsync(tenant)).Subject);
    }

    [Fact]
    public async Task A_member_without_a_role_works_in_the_tenant_with_no_permission()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync();
        await AddMemberAsync(tenant, alice);
        using var client = Fixture.ClientFor(alice);

        Assert.Empty(await PermissionsAsync(client, tenant));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(NotesOf(tenant), Cancellation)).StatusCode);
    }

    [Fact]
    public async Task A_role_outside_the_configuration_is_refused()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync();

        var result = await Fixture.InDirectoryAsync(directory =>
            directory.AddMemberAsync(tenant, alice, [TenancyFixture.Reader, "Owner"], Cancellation));

        Assert.Equal("tenant.unknown_role", result.Error.Code);
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(alice, Cancellation)));
    }

    [Fact]
    public async Task A_tenant_or_a_membership_that_doesnt_exist_is_not_found()
    {
        var alice = Subject();
        var missing = Guid.NewGuid();
        var tenant = await Fixture.AddTenantAsync();

        var errors = await Fixture.InDirectoryAsync(async directory => new[]
        {
            (await directory.AddMemberAsync(missing, alice, [TenancyFixture.Reader], Cancellation)).Error.Code,
            (await directory.RemoveMemberAsync(tenant, alice, Cancellation)).Error.Code,
            (await directory.SuspendAsync(missing, Cancellation)).Error.Code,
            (await directory.CloseAsync(missing, Cancellation)).Error.Code,
            (await directory.ActivateAsync(missing, Cancellation)).Error.Code,
            (await directory.MembersAsync(missing, Cancellation)).Error.Code,
            (await directory.RenameAsync(missing, "Renamed", Cancellation)).Error.Code
        });

        Assert.Equal(
            ["tenant.not_found", "tenant.member_not_found", "tenant.not_found", "tenant.not_found", "tenant.not_found",
                "tenant.not_found", "tenant.not_found"],
            errors);
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(alice, Cancellation)));
    }

    [Fact]
    public async Task A_membership_ended_and_added_again_in_one_scope_is_there()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync();

        var memberships = await Fixture.InDirectoryAsync(async directory =>
        {
            Assert.True((await directory.AddMemberAsync(tenant, alice, [TenancyFixture.Reader], Cancellation)).IsSuccess);
            Assert.True((await directory.RemoveMemberAsync(tenant, alice, Cancellation)).IsSuccess);
            Assert.True((await directory.AddMemberAsync(tenant, alice, [TenancyFixture.Reader], Cancellation)).IsSuccess);
            return await directory.TenantsOfAsync(alice, Cancellation);
        });

        Assert.Equal([tenant], memberships.Select(membership => membership.TenantId));
    }

    [Fact]
    public async Task Two_simultaneous_adds_of_one_member_both_succeed_and_the_later_ones_roles_stay()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync();

        // The other call finds no member either and saves first.
        Fixture.StoreRace.RunBeforeNextSave(() => AddMemberAsync(tenant, alice, TenancyFixture.Reader));
        await AddMemberAsync(tenant, alice, TenancyFixture.Writer);

        var member = Assert.Single(await MembersAsync(tenant, scopeTenant: null));
        Assert.Equal(alice, member.Subject);
        Assert.Equal([TenancyFixture.Writer], member.Roles);
    }

    [Fact]
    public async Task An_add_that_fails_for_another_reason_still_throws()
    {
        var tenant = await Fixture.AddTenantAsync();

        // The tenant goes between the check and the save, so the membership's foreign key fails.
        Fixture.StoreRace.RunBeforeNextSave(() => Fixture.InDirectoryAsync(async directory =>
        {
            Assert.True((await directory.CloseAsync(tenant, Cancellation)).IsSuccess);
            Assert.True((await directory.DeleteAsync(tenant, Cancellation)).IsSuccess);
        }));

        await Assert.ThrowsAsync<DbUpdateException>(() => AddMemberAsync(tenant, Subject(), TenancyFixture.Writer));
    }

    [Fact]
    public async Task The_tenants_of_a_subject_are_its_active_memberships_with_their_roles_by_name()
    {
        var alice = Subject();
        // Opened in another order than their names': the list goes by name.
        var (beta, alpha, suspended) = await Fixture.InDirectoryAsync(async directory => (
            await directory.CreateAsync("Beta", Cancellation),
            await directory.CreateAsync("Alpha", Cancellation),
            await directory.CreateAsync("Suspended", Cancellation)));
        await AddMemberAsync(beta, alice, TenancyFixture.Reader, TenancyFixture.Writer);
        await AddMemberAsync(alpha, alice, TenancyFixture.Reader);
        await AddMemberAsync(alpha, Subject(), TenancyFixture.Writer);
        await AddMemberAsync(suspended, alice, TenancyFixture.Writer);
        await Fixture.InDirectoryAsync(async directory =>
            Assert.True((await directory.SuspendAsync(suspended, Cancellation)).IsSuccess));

        var memberships = await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(alice, Cancellation));

        Assert.Equal([alpha, beta], memberships.Select(membership => membership.TenantId));
        Assert.Equal(["Alpha", "Beta"], memberships.Select(membership => membership.Name), StringComparer.Ordinal);
        Assert.Equal([TenancyFixture.Reader], memberships[0].Roles);
        Assert.Equal([TenancyFixture.Reader, TenancyFixture.Writer], memberships[1].Roles);
    }

    [Fact]
    public async Task The_members_of_a_tenant_are_its_own_with_their_roles_whatever_tenant_the_scope_is_in()
    {
        var (alice, bob, carol) = (Subject(), Subject(), Subject());
        var (mine, theirs) = (await Fixture.AddTenantAsync(), await Fixture.AddTenantAsync(carol));
        await AddMemberAsync(mine, alice, TenancyFixture.Reader, TenancyFixture.Writer);
        await AddMemberAsync(mine, bob);
        // Alice is in the other tenant too, with another role: neither the member nor the role may cross over.
        await AddMemberAsync(theirs, alice, TenancyFixture.Reader);

        foreach (var scopeTenant in new Guid?[] { null, mine, theirs })
        {
            var members = await MembersAsync(mine, scopeTenant);

            Assert.Equal(new[] { alice, bob }.Order(StringComparer.Ordinal),
                members.Select(member => member.Subject).Order(StringComparer.Ordinal));
            Assert.Equal([TenancyFixture.Reader, TenancyFixture.Writer],
                members.Single(member => string.Equals(member.Subject, alice, StringComparison.Ordinal)).Roles);
            Assert.Empty(members.Single(member => string.Equals(member.Subject, bob, StringComparison.Ordinal)).Roles);
        }
    }

    [Fact]
    public async Task The_members_of_a_tenant_are_listed_in_every_status()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);

        await ChangeAsync(directory => directory.SuspendAsync(tenant, Cancellation));
        Assert.Equal([alice], (await MembersAsync(tenant)).Select(member => member.Subject), StringComparer.Ordinal);
        await ChangeAsync(directory => directory.CloseAsync(tenant, Cancellation));
        Assert.Equal([alice], (await MembersAsync(tenant)).Select(member => member.Subject), StringComparer.Ordinal);
        await MarkDeletingAsync(tenant);
        Assert.Equal([alice], (await MembersAsync(tenant)).Select(member => member.Subject), StringComparer.Ordinal);
    }

    // What a member's own screen or a rule about one member asks, without reading the whole tenant.
    [Fact]
    public async Task One_member_is_read_with_the_roles_held_in_that_tenant_in_every_status()
    {
        var alice = Subject();
        var (tenant, other) = (await Fixture.AddTenantAsync(), await Fixture.AddTenantAsync());
        await AddMemberAsync(tenant, alice, TenancyFixture.Reader, TenancyFixture.Writer);
        await AddMemberAsync(tenant, Subject(), TenancyFixture.Reader);
        await AddMemberAsync(other, alice, TenancyFixture.Reader);

        var member = await MemberAsync(tenant, alice);

        Assert.NotNull(member);
        Assert.Equal(alice, member.Subject);
        Assert.Equal([TenancyFixture.Reader, TenancyFixture.Writer], member.Roles);
        await ChangeAsync(directory => directory.CloseAsync(tenant, Cancellation));
        Assert.Equal(alice, (await MemberAsync(tenant, alice))?.Subject);
    }

    [Fact]
    public async Task Somebody_who_is_not_a_member_and_an_unknown_tenant_have_no_member_to_read()
    {
        var alice = Subject();
        await Fixture.AddTenantAsync(alice);

        Assert.Null(await MemberAsync(await Fixture.AddTenantAsync(), alice));
        Assert.Null(await MemberAsync(Guid.NewGuid(), alice));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => MemberAsync(Guid.NewGuid(), " "));
    }

    // Unlike an unknown tenant, which is not found.
    [Fact]
    public async Task A_tenant_without_members_has_an_empty_member_list() =>
        Assert.Empty(await MembersAsync(await Fixture.AddTenantAsync()));

    // "This person belongs to no other tenant" is a security rule: a suspended or closed tenant can be active again.
    [Fact]
    public async Task The_memberships_of_a_subject_count_every_tenant_with_its_status_where_the_tenants_count_the_active()
    {
        var alice = Subject();
        // Opened in another order than their names': the list goes by name.
        var (suspended, deleting, active, closed) = await Fixture.InDirectoryAsync(async directory => (
            await directory.CreateAsync("Delta, suspended", Cancellation),
            await directory.CreateAsync("Charlie, deleting", Cancellation),
            await directory.CreateAsync("Alpha, active", Cancellation),
            await directory.CreateAsync("Bravo, closed", Cancellation)));
        foreach (var tenant in new[] { suspended, deleting, active })
            await AddMemberAsync(tenant, alice, TenancyFixture.Reader);
        await AddMemberAsync(closed, alice, TenancyFixture.Reader, TenancyFixture.Writer);
        await AddMemberAsync(await Fixture.AddTenantAsync(), Subject(), TenancyFixture.Writer);
        await ChangeAsync(directory => directory.SuspendAsync(suspended, Cancellation));
        await ChangeAsync(directory => directory.CloseAsync(closed, Cancellation));
        await MarkDeletingAsync(deleting);

        var memberships = await Fixture.InDirectoryAsync(directory => directory.MembershipsOfAsync(alice, Cancellation));

        Assert.Equal(
            [
                (active, "Alpha, active", TenantStatus.Active),
                (closed, "Bravo, closed", TenantStatus.Closed),
                (deleting, "Charlie, deleting", TenantStatus.Deleting),
                (suspended, "Delta, suspended", TenantStatus.Suspended)
            ],
            memberships.Select(membership => (membership.TenantId, membership.Name, membership.Status)));
        Assert.Equal([TenancyFixture.Reader], memberships[0].Roles);
        Assert.Equal([TenancyFixture.Reader, TenancyFixture.Writer], memberships[1].Roles);
        Assert.Equal([active], (await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(alice, Cancellation)))
            .Select(tenant => tenant.TenantId));
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.MembershipsOfAsync(Subject(), Cancellation)));
    }

    [Fact]
    public async Task A_renamed_tenant_shows_its_new_name_at_once_and_no_other_tenant_changes()
    {
        var alice = Subject();
        var (renamed, other) = (await Fixture.AddTenantAsync(alice), await Fixture.AddTenantAsync(alice));
        using var client = Fixture.ClientFor(alice);
        Assert.Equal([NotesPermissions.Read, NotesPermissions.Write], await PermissionsAsync(client, renamed));
        var longest = new string('n', 200);

        await ChangeAsync(directory => directory.RenameAsync(renamed, "Renamed", Cancellation));
        Assert.Equal(("Renamed", TenantStatus.Active), await NameAndStatusAsync(alice, renamed));
        Assert.Equal(("Tenant", TenantStatus.Active), await NameAndStatusAsync(alice, other));

        // The same name again is no error, and the longest a new tenant may have fits.
        await ChangeAsync(directory => directory.RenameAsync(renamed, "Renamed", Cancellation));
        await ChangeAsync(directory => directory.RenameAsync(renamed, longest, Cancellation));
        Assert.Equal((longest, TenantStatus.Active), await NameAndStatusAsync(alice, renamed));
        Assert.Equal([NotesPermissions.Read, NotesPermissions.Write], await PermissionsAsync(client, renamed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task A_blank_name_is_refused_for_a_renamed_tenant_as_for_a_new_one(string? name)
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            Fixture.InDirectoryAsync(directory => directory.CreateAsync(name!, Cancellation)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            Fixture.InDirectoryAsync(directory => directory.RenameAsync(tenant, name!, Cancellation)));

        Assert.Equal(("Tenant", TenantStatus.Active), await NameAndStatusAsync(alice, tenant));
    }

    // PostgreSQL's text holds no NUL and fails the statement; SQL Server and SQLite would store it. One answer on each.
    [Fact]
    public async Task A_name_or_a_subject_with_a_nul_is_refused_and_never_found()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        const string nul = "a\0b";

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Fixture.InDirectoryAsync(directory => directory.CreateAsync(nul, Cancellation)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Fixture.InDirectoryAsync(directory => directory.RenameAsync(tenant, nul, Cancellation)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Fixture.InDirectoryAsync(directory => directory.AddMemberAsync(tenant, nul, [TenancyFixture.Reader], Cancellation)));

        Assert.Equal("tenant.member_not_found", (await Fixture.InDirectoryAsync(directory =>
            directory.RemoveMemberAsync(tenant, nul, Cancellation))).Error.Code);
        Assert.Null(await MemberAsync(tenant, nul));
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(nul, Cancellation)));
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.MembershipsOfAsync(nul, Cancellation)));
        Assert.Equal(("Tenant", TenantStatus.Active), await NameAndStatusAsync(alice, tenant));
    }

    [Fact]
    public async Task A_name_over_the_limit_is_refused_for_a_renamed_tenant_as_for_a_new_one()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        var tooLong = new string('n', 201);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Fixture.InDirectoryAsync(directory => directory.CreateAsync(tooLong, Cancellation)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Fixture.InDirectoryAsync(directory => directory.RenameAsync(tenant, tooLong, Cancellation)));

        Assert.Equal(("Tenant", TenantStatus.Active), await NameAndStatusAsync(alice, tenant));
    }

    [Fact]
    public async Task A_suspended_or_closed_tenant_is_renamed_without_reopening_it_or_restarting_its_retention()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        await ChangeAsync(directory => directory.SuspendAsync(tenant, Cancellation));
        await ChangeAsync(directory => directory.RenameAsync(tenant, "While suspended", Cancellation));
        Assert.Equal(("While suspended", TenantStatus.Suspended), await NameAndStatusAsync(alice, tenant));

        await ChangeAsync(directory => directory.CloseAsync(tenant, Cancellation));
        var closedBy = TimeProvider.System.GetUtcNow();
        // Past the clock's resolution, so a retention the rename restarted would start after closedBy.
        await Task.Delay(TimeSpan.FromMilliseconds(50), Cancellation);
        await ChangeAsync(directory => directory.RenameAsync(tenant, "While closed", Cancellation));

        Assert.Equal(("While closed", TenantStatus.Closed), await NameAndStatusAsync(alice, tenant));
        Assert.Contains(tenant, await Fixture.InDirectoryAsync(directory =>
            directory.ClosedBeforeAsync(closedBy.AddMilliseconds(20), Cancellation)));
    }

    [Fact]
    public async Task An_event_handler_works_in_the_tenant_that_saved_the_event_and_continues_the_requests_trace()
    {
        var alice = Subject();
        var (mine, theirs) = (await Fixture.AddTenantAsync(alice), await Fixture.AddTenantAsync());
        await AddNoteAsync(mine, "mine");
        await AddNoteAsync(theirs, "theirs");
        var trace = ActivityTraceId.CreateRandom();
        using var listener = ListenToTrace(trace);
        using var client = Fixture.ClientFor(alice);
        var text = $"added {Guid.NewGuid()}";
        using var request = new HttpRequestMessage(HttpMethod.Post, NotesOf(mine));
        request.Content = JsonContent.Create(new { text });
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");

        using var created = await client.SendAsync(request, Cancellation);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var handled = await Fixture.HandledAsync(text);

        Assert.Equal(mine, handled.Tenant);
        Assert.Equal([text, "mine"], handled.Texts);
        Assert.Equal(trace, handled.Trace);
    }

    [Fact]
    public async Task A_suspended_tenant_works_again_once_reactivated()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        await AddNoteAsync(tenant, "alice's");
        using var client = Fixture.ClientFor(alice);
        await ChangeAsync(directory => directory.SuspendAsync(tenant, Cancellation));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(NotesOf(tenant), Cancellation)).StatusCode);

        // The 403 above was cached with the caller's permissions; the reactivation drops it.
        await ChangeAsync(directory => directory.ActivateAsync(tenant, Cancellation));

        Assert.Equal(["alice's"], (await client.GetFromJsonAsync<string[]>(NotesOf(tenant), Cancellation))!);
    }

    [Fact]
    public async Task A_closed_tenant_gives_no_access_keeps_its_data_and_can_be_reopened()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        await AddNoteAsync(tenant, "alice's");
        using var client = Fixture.ClientFor(alice);
        Assert.Equal(["alice's"], (await client.GetFromJsonAsync<string[]>(NotesOf(tenant), Cancellation))!);

        await ChangeAsync(directory => directory.CloseAsync(tenant, Cancellation));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(NotesOf(tenant), Cancellation)).StatusCode);
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(alice, Cancellation)));
        Assert.Equal(["alice's"], await TextsAsync(tenant));
        // Suspending is for an open tenant: a closed one stays closed, so its retention keeps running.
        Assert.Equal("tenant.closed",
            (await Fixture.InDirectoryAsync(directory => directory.SuspendAsync(tenant, Cancellation))).Error.Code);

        await ChangeAsync(directory => directory.ActivateAsync(tenant, Cancellation));

        Assert.Equal(["alice's"], (await client.GetFromJsonAsync<string[]>(NotesOf(tenant), Cancellation))!);
    }

    [Fact]
    public async Task Only_a_closed_tenant_can_be_deleted()
    {
        var tenant = await Fixture.AddTenantAsync(Subject());
        await AddNoteAsync(tenant, "kept");

        Assert.Equal("tenant.not_closed", await DeletionErrorAsync(tenant));
        await ChangeAsync(directory => directory.SuspendAsync(tenant, Cancellation));
        Assert.Equal("tenant.not_closed", await DeletionErrorAsync(tenant));
        Assert.Equal("tenant.not_found", await DeletionErrorAsync(Guid.NewGuid()));

        Assert.Equal(["kept"], await TextsAsync(tenant));
    }

    [Fact]
    public async Task A_tenant_whose_deletion_stopped_half_way_stays_closed_to_every_change_and_the_deletion_finishes_it()
    {
        var alice = Subject();
        var tenant = await Fixture.AddTenantAsync(alice);
        await AddNoteAsync(tenant, "left");
        await ChangeAsync(directory => directory.CloseAsync(tenant, Cancellation));
        // Where a deletion that failed after claiming the tenant leaves it.
        await MarkDeletingAsync(tenant);

        var refusals = await Fixture.InDirectoryAsync(async directory => new[]
        {
            (await directory.ActivateAsync(tenant, Cancellation)).Error.Code,
            (await directory.SuspendAsync(tenant, Cancellation)).Error.Code,
            (await directory.CloseAsync(tenant, Cancellation)).Error.Code,
            (await directory.RenameAsync(tenant, "Renamed", Cancellation)).Error.Code
        });
        Assert.Equal(["tenant.deleting", "tenant.deleting", "tenant.deleting", "tenant.deleting"], refusals);
        Assert.Equal(("Tenant", TenantStatus.Deleting), await NameAndStatusAsync(alice, tenant));
        Assert.Contains(tenant, await Fixture.InDirectoryAsync(directory =>
            directory.ClosedBeforeAsync(DateTimeOffset.MaxValue, Cancellation)));

        await ChangeAsync(directory => directory.DeleteAsync(tenant, Cancellation));

        Assert.Empty(await TextsAsync(tenant));
        Assert.Equal("tenant.not_found", await DeletionErrorAsync(tenant));
    }

    [Fact]
    public async Task Deleting_a_closed_tenant_removes_the_rows_its_modules_own_filters_hide()
    {
        var tenant = await Fixture.AddTenantAsync();
        await AddNoteAsync(tenant, "archived", archived: true);
        await ChangeAsync(directory => directory.CloseAsync(tenant, Cancellation));

        await ChangeAsync(directory => directory.DeleteAsync(tenant, Cancellation));

        Assert.Equal((0, 0), await RowsOfAsync(tenant));
    }

    [Fact]
    public async Task Deleting_a_closed_tenant_removes_its_rows_its_outbox_and_its_memberships_and_nothing_else()
    {
        var (alice, bob) = (Subject(), Subject());
        var (mine, theirs) = (await Fixture.AddTenantAsync(alice), await Fixture.AddTenantAsync(bob));
        // A note added over HTTP leaves a message in the outbox, kept after its handler ran.
        var (myText, theirText) = ($"mine {Guid.NewGuid()}", $"theirs {Guid.NewGuid()}");
        await PostNoteAsync(alice, mine, myText);
        await PostNoteAsync(bob, theirs, theirText);
        await Fixture.HandledAsync(myText);
        await Fixture.HandledAsync(theirText);
        await AddReminderAsync(mine);
        await AddReminderAsync(theirs);
        await ChangeAsync(directory => directory.CloseAsync(mine, Cancellation));

        await ChangeAsync(directory => directory.DeleteAsync(mine, Cancellation));

        Assert.Equal((0, 0), await RowsOfAsync(mine));
        Assert.Equal((1, 1), await RowsOfAsync(theirs));
        var outbox = await Fixture.OutboxTenantsAsync();
        Assert.DoesNotContain(mine, outbox);
        Assert.Contains(theirs, outbox);
        Assert.Empty(await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(alice, Cancellation)));
        Assert.Single(await Fixture.InDirectoryAsync(directory => directory.TenantsOfAsync(bob, Cancellation)));
        Assert.Equal("tenant.not_found",
            (await Fixture.InDirectoryAsync(directory => directory.ActivateAsync(mine, Cancellation))).Error.Code);
    }

    [Fact]
    public async Task The_tenants_closed_before_a_time_are_the_ones_whose_retention_has_passed()
    {
        var (closed, open) = (await Fixture.AddTenantAsync(), await Fixture.AddTenantAsync());
        var beforeClosing = TimeProvider.System.GetUtcNow();
        await ChangeAsync(directory => directory.CloseAsync(closed, Cancellation));
        var afterClosing = TimeProvider.System.GetUtcNow();

        var passed = await Fixture.InDirectoryAsync(directory =>
            directory.ClosedBeforeAsync(afterClosing.AddSeconds(1), Cancellation));
        var notYet = await Fixture.InDirectoryAsync(directory =>
            directory.ClosedBeforeAsync(beforeClosing.AddSeconds(-1), Cancellation));

        Assert.Contains(closed, passed);
        Assert.DoesNotContain(open, passed);
        Assert.DoesNotContain(closed, notYet);
    }

    [Fact]
    public async Task A_cutoff_in_another_offset_is_the_same_moment()
    {
        var closed = await Fixture.AddTenantAsync();
        var beforeClosing = TimeProvider.System.GetUtcNow();
        await ChangeAsync(directory => directory.CloseAsync(closed, Cancellation));
        var afterClosing = TimeProvider.System.GetUtcNow();
        var istanbul = TimeSpan.FromHours(3);

        var passed = await Fixture.InDirectoryAsync(directory =>
            directory.ClosedBeforeAsync(afterClosing.AddSeconds(1).ToOffset(istanbul), Cancellation));
        var notYet = await Fixture.InDirectoryAsync(directory =>
            directory.ClosedBeforeAsync(beforeClosing.AddSeconds(-1).ToOffset(istanbul), Cancellation));

        Assert.Contains(closed, passed);
        Assert.DoesNotContain(closed, notYet);
    }

    private static string Subject() => Guid.NewGuid().ToString();

    private Task ChangeAsync(Func<TenantDirectory, Task<Result>> change) =>
        Fixture.InDirectoryAsync(async directory => Assert.True((await change(directory)).IsSuccess));

    // The tenant's members, asked for in a scope of its own that works in scopeTenant, or in none.
    private Task<TenantMember?> MemberAsync(Guid tenant, string subject) =>
        Fixture.InDirectoryAsync(directory => directory.MemberAsync(tenant, subject, Cancellation));

    private async Task<IReadOnlyList<TenantMember>> MembersAsync(Guid tenant, Guid? scopeTenant = null)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        if (scopeTenant is { } id)
            scope.ServiceProvider.GetRequiredService<TenantContext>().Use(id);

        var members = await scope.ServiceProvider.GetRequiredService<TenantDirectory>().MembersAsync(tenant, Cancellation);
        Assert.True(members.IsSuccess);
        return members.Value;
    }

    private async Task<(string Name, TenantStatus Status)> NameAndStatusAsync(string member, Guid tenant)
    {
        var memberships = await Fixture.InDirectoryAsync(directory => directory.MembershipsOfAsync(member, Cancellation));
        var membership = Assert.Single(memberships, membership => membership.TenantId == tenant);
        return (membership.Name, membership.Status);
    }

    private async Task<string> DeletionErrorAsync(Guid tenant) =>
        (await Fixture.InDirectoryAsync(directory => directory.DeleteAsync(tenant, Cancellation))).Error.Code;

    private async Task PostNoteAsync(string subject, Guid tenant, string text)
    {
        using var client = Fixture.ClientFor(subject);
        using var created = await client.PostAsJsonAsync(NotesOf(tenant), new { text }, Cancellation);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    // A reminder about one of the tenant's notes.
    private Task<int> AddReminderAsync(Guid tenant) =>
        Fixture.InScopeAsync(tenant, async notes =>
        {
            notes.Reminders.Add(new Reminder(await notes.Notes.Select(note => note.Id).FirstAsync(Cancellation)));
            return await notes.SaveChangesAsync(Cancellation);
        });

    // The tenant's notes and reminders, read across tenants: what a deletion leaves.
    private Task<(int Notes, int Reminders)> RowsOfAsync(Guid tenant) =>
        Fixture.InScopeAsync(tenant: null, async notes => (
            await notes.Notes.IgnoreQueryFilters([TenantQueryFilter.Name, NotesDbContext.Unarchived])
                .CountAsync(note => note.TenantId == tenant, Cancellation),
            await notes.Reminders.IgnoreQueryFilters([TenantQueryFilter.Name])
                .CountAsync(reminder => reminder.TenantId == tenant, Cancellation)));

    // Records the activities of one trace only, the request's (ASP.NET Core) and the outbox handler's: listeners are
    // process-wide, and the other tests' requests and handlers stay as they were.
    private static ActivityListener ListenToTrace(ActivityTraceId trace)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Microsoft.AspNetCore" or OutboxDispatcherSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                options.Parent.TraceId == trace ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    // The ActivitySource of the outbox handlers' spans (NovaCore.EntityFrameworkCore, internal).
    private const string OutboxDispatcherSource = "NovaCore.EntityFrameworkCore";

    private static Uri NotesOf(Guid tenant) => new($"/api/v1/tenants/{tenant}/notes", UriKind.Relative);

    private Task AddMemberAsync(Guid tenant, string subject, params string[] roles) =>
        Fixture.InDirectoryAsync(async directory =>
            Assert.True((await directory.AddMemberAsync(tenant, subject, roles, Cancellation)).IsSuccess));

    private static async Task<string[]> PermissionsAsync(HttpClient client, Guid tenant) =>
        (await client.GetFromJsonAsync<string[]>(new Uri($"/api/v1/tenants/{tenant}/permissions", UriKind.Relative), Cancellation))!;

    private Task<Guid> AddNoteAsync(Guid? tenant, string text, bool archived = false, bool synchronous = false) =>
        Fixture.InScopeAsync(tenant, async notes =>
        {
            var note = new Note(text) { Archived = archived };
            notes.Notes.Add(note);
            await SaveAsync(notes, synchronous);
            return note.Id;
        });

    // EF Core runs an interceptor's synchronous and asynchronous methods apart, so the write guard needs both.
    private static Task<int> SaveAsync(NotesDbContext notes, bool synchronous) =>
        synchronous ? Task.FromResult(Save(notes)) : notes.SaveChangesAsync(Cancellation);

    private static int Save(NotesDbContext notes) => notes.SaveChanges();

    // The tenancy store's types are the add-on's own; its table is changed with SQL every provider runs.
    private async Task MarkDeletingAsync(Guid tenant)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<MultiTenancyDbContext>();
        var sql = new PortableSql(store);
        // Only names, quoted by the provider, go into the text; the values are parameters.
        var update = $"UPDATE {sql.Table("tenants")} SET {sql.Column("Status")} = {{0}} WHERE {sql.Column("Id")} = {{1}}";
        Assert.Equal(1, await store.Database.ExecuteSqlRawAsync(update, [(int)TenantStatus.Deleting, tenant], Cancellation));
    }

    // Ends a membership without the directory, which then has dropped nothing from the cache.
    private async Task DeleteMembershipRowAsync(Guid tenant, string subject)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<MultiTenancyDbContext>();
        var sql = new PortableSql(store);
        var delete = $"DELETE FROM {sql.Table("memberships")} WHERE {sql.Column("TenantId")} = {{0}} AND {sql.Column("Subject")} = {{1}}";
        Assert.Equal(1, await store.Database.ExecuteSqlRawAsync(delete, [tenant, subject], Cancellation));
    }

    private Task<List<string>> TextsAsync(Guid? tenant) =>
        Fixture.InScopeAsync(tenant, notes => notes.Notes.Select(n => n.Text).ToListAsync(Cancellation));
}
