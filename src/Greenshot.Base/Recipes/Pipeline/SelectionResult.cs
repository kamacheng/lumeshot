/*
 * Greenshot - a free and open source screenshot tool
 * Copyright (C) 2007-2026 Thomas Braun, Jens Klingen, Robin Krom
 *
 * For more information see: https://getgreenshot.org/
 * The Greenshot project is hosted on GitHub https://github.com/greenshot/greenshot
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System.Threading.Tasks;
using Dapplo.Windows.Common.Structs;
using Dapplo.Windows.Desktop;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Interfaces.Capture;

namespace Greenshot.Base.Recipes.Pipeline
{
    /// <summary>
    /// Encapsulates the outcome of an interactive user selection on the screen. A declined selection is null, not a result.
    /// </summary>
    public class SelectionResult
    {
        public NativeRect SelectedRegion { get; set; } = NativeRect.Empty;
        public IInteropWindow SelectedWindow { get; set; }
        public CaptureMode FinalMode { get; set; } = CaptureMode.Region;

        /// <summary>
        /// The tool which made the selection
        /// </summary>
        public ICaptureTool Tool { get; set; }

        /// <summary>
        /// Explicit destination chosen in LumeShot's in-place toolbar/shortcuts (e.g. Clipboard, FileDialog, Viewer).
        /// </summary>
        public string OverrideDestination { get; set; }

        /// <summary>
        /// Pre-rendered merged bitmap (base crop + annotations) created on the UI thread when annotations exist.
        /// </summary>
        public System.Drawing.Bitmap AnnotatedImage { get; set; }

        /// <summary>
        /// Live vector annotations list (List&lt;AnnotationItem&gt;) carried to PinWindow for secondary editing.
        /// </summary>
        public object Annotations { get; set; }

        /// <summary>
        /// Optional background task encoding PNG+DIB clipboard formats in parallel while the capture overlay closes.
        /// </summary>
        public Task<ClipboardHelper.ClipboardContent> PreEncodedClipboardTask { get; set; }

        /// <summary>
        /// Pre-extracted/edited OCR text chosen interactively in T mode (supports skip-line, intra-line word sweep, and inline editor).
        /// </summary>
        public string PreExtractedOcrText { get; set; }
    }
}
