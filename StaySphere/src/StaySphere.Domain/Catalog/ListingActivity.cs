namespace StaySphere.Domain.Catalog;

public enum ListingActivity
{
    /// <summary>Someone opened the listing page.</summary>
    View,
    /// <summary>Someone got a price for dates (the booking widget's quote).</summary>
    PriceCheck,
}

/// <summary>
/// Daily, de-duplicated counters for a listing: how many distinct visitors viewed it and checked a price that day.
/// Only counts — no visitor identities are stored. Feeds the host performance dashboard's funnel.
/// </summary>
public sealed class ListingDailyStat
{
    private ListingDailyStat() { }

    public ListingDailyStat(Guid propertyId, DateOnly date, ListingActivity first)
    {
        PropertyId = propertyId;
        Date = date;
        Add(first);
    }

    public Guid PropertyId { get; private set; }
    public DateOnly Date { get; private set; }
    public int Views { get; private set; }
    public int PriceChecks { get; private set; }

    public void Add(ListingActivity activity)
    {
        if (activity == ListingActivity.View) Views++;
        else PriceChecks++;
    }
}
