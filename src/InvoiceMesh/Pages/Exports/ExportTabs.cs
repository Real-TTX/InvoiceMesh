using InvoiceMesh.UiKit;

namespace InvoiceMesh.Pages.Exports;

/// <summary>The three pages of the exports: download a file now, how a file looks, and what goes out by itself (for administrators).</summary>
public static class ExportTabs
{
    public static LinkTabsModel Of(string selected, bool admin)
    {
        List<LinkTab> tabs = [new("now", "Exportieren", "/Exports"), new("profiles", "Profile", "/Exports/Profiles")];
        if (admin)
        {
            tabs.Add(new LinkTab("plans", "Automatisch", "/Admin/ExportPlans"));
        }

        return new LinkTabsModel("Exporte", tabs, selected);
    }
}
