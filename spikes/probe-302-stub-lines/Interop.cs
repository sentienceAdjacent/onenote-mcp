// Spike #302: this probe's own early-bound OneNote IApplication (CLAUDE.md: IDispatch late binding fails).
// Same vtable as src/OneNoteMcp.Com/Interop/IApplication.cs, declared here so the probe doesn't use the Com project's
// internals. InterfaceIsDual keeps slots 0-6 implicit; only slots 7-15 are declared (a vtable prefix is safe, the order
// is load-bearing). DateTime marshals as VT_DATE; pass UTC.
using System.Runtime.InteropServices;

namespace Probe302;

[ComImport]
[Guid("452AC71A-B655-4967-A208-A4CC39DD7949")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IApplication
{
    // slot 7
    void GetHierarchy([MarshalAs(UnmanagedType.BStr)] string bstrStartNodeID, int hsScope,
        [MarshalAs(UnmanagedType.BStr)] out string pbstrHierarchyXmlOut, XMLSchema xsSchema);

    // slot 8
    void UpdateHierarchy([MarshalAs(UnmanagedType.BStr)] string bstrChangesXmlIn, XMLSchema xsSchema);

    // slot 9
    void OpenHierarchy([MarshalAs(UnmanagedType.BStr)] string bstrPath, [MarshalAs(UnmanagedType.BStr)] string bstrRelativeToObjectID,
        [MarshalAs(UnmanagedType.BStr)] out string pbstrObjectID, int cftIfNotExist);

    // slot 10
    void DeleteHierarchy([MarshalAs(UnmanagedType.BStr)] string bstrObjectID, DateTime dateExpectedLastModified,
        [MarshalAs(UnmanagedType.VariantBool)] bool deletePermanently);

    // slot 11
    void CreateNewPage([MarshalAs(UnmanagedType.BStr)] string bstrSectionID, [MarshalAs(UnmanagedType.BStr)] out string pbstrPageID,
        NewPageStyle npsNewPageStyle);

    // slot 12
    void CloseNotebook([MarshalAs(UnmanagedType.BStr)] string bstrNotebookID, [MarshalAs(UnmanagedType.VariantBool)] bool force);

    // slot 13
    void GetHierarchyParent([MarshalAs(UnmanagedType.BStr)] string bstrObjectID, [MarshalAs(UnmanagedType.BStr)] out string pbstrParentID);

    // slot 14
    void GetPageContent([MarshalAs(UnmanagedType.BStr)] string bstrPageID, [MarshalAs(UnmanagedType.BStr)] out string pbstrPageXmlOut,
        PageInfo pageInfoToExport, XMLSchema xsSchema);

    // slot 15
    void UpdatePageContent([MarshalAs(UnmanagedType.BStr)] string bstrPageChangesXmlIn, DateTime dateExpectedLastModified,
        XMLSchema xsSchema, [MarshalAs(UnmanagedType.VariantBool)] bool force);
}

internal enum XMLSchema { xs2013 = 2 }

internal enum PageInfo { piBasic = 0, piAll = 7 }

internal enum NewPageStyle { npsDefault = 0, npsBlankPageWithTitle = 1, npsBlankPageNoTitle = 2 }

internal static class OneNoteClsid
{
    /// <summary>coclass Application in the OneNote 15 type library.</summary>
    public static readonly Guid Application = new("D7FAC39E-7FF1-49AA-98CF-A1DDD316337E");
}
