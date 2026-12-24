namespace NovaCore.MultiTenancy;

/// <summary>Where a tenant is in its life cycle. Only an active tenant is resolved for a request.</summary>
public enum TenantStatus
{
    /// <summary>Its members work in it.</summary>
    Active = 0,

    /// <summary>Temporarily out of reach: no member works in it until it is reactivated.</summary>
    Suspended = 1,

    /// <summary>
    /// Offboarded: no member works in it, its data is kept until it is deleted (the product's retention) and it can be
    /// reopened until then.
    /// </summary>
    Closed = 2,

    /// <summary>
    /// Being deleted (<see cref="TenantDirectory.DeleteAsync"/>): out of reach, and no longer reopened, suspended,
    /// closed or renamed.
    /// A deletion that failed half way leaves it here; repeating the deletion finishes it.
    /// </summary>
    Deleting = 3
}
