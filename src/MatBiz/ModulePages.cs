using MatBiz.Core.Business;
using MatBiz.Pages;

namespace MatBiz;

/// <summary>Everything the modules of this client bring along: the kinds of their records and their pages. A new module gets one line in each of the two.</summary>
internal static class ModulePages
{
    /// <summary>The kinds, before the sync starts.</summary>
    public static void RegisterKinds()
    {
        ShellService.RegisterKinds();
        ContactService.RegisterKinds();
        ItemService.RegisterKinds();
        DocumentService.RegisterKinds();
        DeliveryService.RegisterKinds();
        StockService.RegisterKinds();
        PurchasingService.RegisterKinds();
    }

    /// <summary>The pages, before the main window is made.</summary>
    public static void Register()
    {
        ContactPages.Register();
        ItemPages.Register();
        DocumentPages.Register();
        StockPages.Register();
        ReceiptParts.Register();
        ReportPages.Register();
    }
}
