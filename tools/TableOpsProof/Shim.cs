using System;
using System.Collections.Generic;

namespace Quill.Services
{
    internal static class ThumbnailCache
    {
        public static void Forget(Guid pageId) { }
        public static void Forget(IEnumerable<Guid> pageIds) { }
    }
}

namespace Quill.Controls
{
    public static class PaperTextures
    {
        public static Windows.UI.Color Ground(Quill.Models.NotePage? page) =>
            Windows.UI.Color.FromArgb(255, 0xFA, 0xF9, 0xF5);
    }
}
