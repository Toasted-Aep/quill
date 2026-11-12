// The one type the frozen Legacy copy of LibraryStore needs from outside its own
// files, and NOTHING else.
//
// LibraryStore.DeleteNotebook/DeleteSection/DeletePage call ThumbnailCache.Forget,
// which removes a page's cached PNGs from disk. The real ThumbnailCache cannot be
// linked into a console harness (it renders through the Win2D InkSurface), and this
// harness has no thumbnail cache directory, so doing nothing IS what it does here -
// the same honest stand-in tools/LayerRoundTrip uses. Nothing in SyncSim asserts on
// thumbnails.
//
// It lives in the Legacy namespace because the frozen LibraryStore sits in
// SyncSim.Legacy and resolves the name unqualified.
namespace SyncSim.Legacy
{
    internal static class ThumbnailCache
    {
        public static void Forget(System.Guid pageId) { }
        public static void Forget(System.Collections.Generic.IEnumerable<System.Guid> pageIds) { }
    }
}
