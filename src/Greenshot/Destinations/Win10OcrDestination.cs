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

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Base.Interfaces.Plugin;
using Greenshot.Shell;

namespace Greenshot.Destinations
{
    /// <summary>
    /// Runs offline Windows 11 OCR on the captured image (or uses pre-selected word-level OCR text from T mode),
    /// copies clean CJK+Latin text to the clipboard, and reports the result via LumeShot's smoked-obsidian OSD.
    /// </summary>
    public class Win10OcrDestination : DestinationBase
    {
        public const string DesignationName = "Windows10OCR";
        public const string ExtractedTextMetaDataKey = "lumeshot.ocr_text";

        public override string Designation { get; } = DesignationName;

        public override DestinationDescriptor Descriptor { get; } =
            new DestinationDescriptor("Windows OCR", 3, DestinationIcons.Exe(Path.Combine(Environment.SystemDirectory, "imageres.dll"), 97));

        public override async Task<ExportResult> ExportAsync(ExportRequest request, CancellationToken cancellationToken)
        {
            string fullText = null;
            if (request.Metadata?.MetaData != null
                && request.Metadata.MetaData.TryGetValue(ExtractedTextMetaDataKey, out string preExtracted))
            {
                fullText = preExtracted;
            }

            if (string.IsNullOrWhiteSpace(fullText))
            {
                var ocrFeatures = await OcrLines.GetAsync(request.Metadata, request.Source, null, request.Ui, cancellationToken).ConfigureAwait(false);
                if (ocrFeatures != null && ocrFeatures.Count > 0)
                {
                    fullText = OcrLines.JoinLines(ocrFeatures);
                }
            }

            if (!string.IsNullOrWhiteSpace(fullText))
            {
                await ClipboardService.Current.SetTextAsync(fullText, cancellationToken).ConfigureAwait(false);
                int charCount = fullText.Count(c => !char.IsWhiteSpace(c));
                CinemaOsdWindow.ShowMessage($"已识别并复制 {charCount} 字 · F3 可贴便签", 2000);
            }
            else
            {
                var ocrProvider = SimpleServiceProvider.Current.GetInstance<IOcrProvider>(isOptional: true);
                string msg = ocrProvider == null ? "当前系统未检测到 Windows OCR 引擎" : "未识别到文字";
                CinemaOsdWindow.ShowMessage(msg, 1800, isError: ocrProvider == null);
            }

            // CinemaOsdWindow already presented rich OCR feedback; return Declined so NotificationStep doesn't overwrite it with generic "Exported to: Windows OCR"
            return ExportResult.Declined;
        }
    }
}
