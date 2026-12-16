using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Greenshot.Base.Threading;
using Greenshot.Capturing.Tools;
using Greenshot.Ocr;
using Bitmap = System.Drawing.Bitmap;

namespace Greenshot.Capturing.Views
{
    public partial class CaptureWindow
    {
        private Visibility _beforeRegion;
        private bool ReviewingRegion => RegionWords.Visibility == Visibility.Visible;
        private OcrSelectionModel CaptureWords => ReviewingRegion ? RegionWords.Model : (_activeTool as TextCaptureTool)?.Model;

        private void StartRegionReview()
        {
            if (!_isEditingSelection || _closed || _finishing || ReviewingRegion ||
                _editDragMode != EditDragMode.None || AnnotationHost.IsMouseCaptureWithin) return;

            AnnotationHost.CommitInlineText();
            AnnotationHost.ClearSelection();
            ToolbarHost.CloseOptions();
            ShowRegionReview();
            RegionWords.RecognizeAsync(RenderRegionForOcr, OcrToolbarHost).FireAndLog("Recognize the edited selection", Log);
        }

        private void ShowRegionReview()
        {
            _beforeRegion = ToolbarHost.Visibility;
            ToolbarHost.Visibility = Visibility.Hidden;
            EditChromeLayer.Visibility = EditSizePill.Visibility = Visibility.Visible;
            AnnotationHost.IsHitTestVisible = false;
            Canvas.SetLeft(RegionWords, _editSelectionRect.X);
            Canvas.SetTop(RegionWords, _editSelectionRect.Y);
            RegionWords.Width = _editSelectionRect.Width;
            RegionWords.Height = _editSelectionRect.Height;
            RegionWords.Visibility = Visibility.Visible;
            OcrToolbarHost.Visibility = Visibility.Visible;
            OcrToolbarHost.SetRecognizingState();
            PositionCaptureOcrToolbar();
            OcrToolbarHost.PlayRevealAnimation();
            Cursor = Cursors.Arrow;
        }

        private Bitmap RenderRegionForOcr()
        {
            if (_capture?.Image is not Bitmap bitmap) return null;
            var snapshot = CropBitmapSafe(bitmap, _editSelectionRect);
            if (snapshot == null) return null;
            try
            {
                // Do not fall back to unredacted content if rendering an annotation fails.
                var items = AnnotationHost.CloneItems();
                if (items.Count != 0) AnnotationHost.MergeInto(snapshot, items);
                return snapshot;
            }
            catch
            {
                snapshot.Dispose();
                throw;
            }
        }

        private void OnRegionSelectionChanged()
        {
            if (!ReviewingRegion || _closed) return;
            var model = RegionWords.Model;
            OcrToolbarHost.UpdateFromModel(model);
            if (OcrToolbarHost.IsEditorOpen)
                OcrToolbarHost.SyncEditorTextIfOpen(model.BuildSelectedText(fallbackToAllIfEmpty: true));
        }

        private void LeaveOcr()
        {
            if (!ReviewingRegion)
            {
                Cancel();
                return;
            }
            RegionWords.Visibility = Visibility.Collapsed;
            RegionWords.Reset();
            OcrToolbarHost.Visibility = Visibility.Collapsed;
            OcrToolbarHost.ResetEditor();
            AnnotationHost.IsHitTestVisible = true;
            EditChromeLayer.Visibility = Visibility.Visible;
            ToolbarHost.Visibility = EditSizePill.Visibility = _beforeRegion;
            PositionEditToolbar();
            Focus();
        }
    }
}
