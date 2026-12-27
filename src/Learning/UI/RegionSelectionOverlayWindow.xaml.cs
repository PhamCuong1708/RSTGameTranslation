using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace RSTGameTranslation.Learning.UI;

public sealed record SelectedScreenRegion(
    Rect ScreenDipRect,
    System.Drawing.Rectangle ScreenPixelRect);

/// <summary>
/// Fullscreen transparent drag-selection layer for on-demand comic/region translation.
/// Performs zero OCR and zero API calls until the user releases the mouse over a valid box.
/// </summary>
public partial class RegionSelectionOverlayWindow : Window
{
    private Point _startPoint;
    private bool _isDragging;

    public event EventHandler<SelectedScreenRegion>? RegionSelected;

    public RegionSelectionOverlayWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Close();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(OverlayCanvas);
        _isDragging = true;
        CaptureMouse();

        Canvas.SetLeft(SelectionRect, _startPoint.X);
        Canvas.SetTop(SelectionRect, _startPoint.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
        SelectionRect.Visibility = Visibility.Visible;
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
            return;

        Point current = e.GetPosition(OverlayCanvas);
        double x = Math.Min(_startPoint.X, current.X);
        double y = Math.Min(_startPoint.Y, current.Y);
        double w = Math.Abs(current.X - _startPoint.X);
        double h = Math.Abs(current.Y - _startPoint.Y);

        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = w;
        SelectionRect.Height = h;
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
            return;

        _isDragging = false;
        ReleaseMouseCapture();

        Point endPoint = e.GetPosition(OverlayCanvas);
        double x = Math.Min(_startPoint.X, endPoint.X);
        double y = Math.Min(_startPoint.Y, endPoint.Y);
        double w = Math.Abs(endPoint.X - _startPoint.X);
        double h = Math.Abs(endPoint.Y - _startPoint.Y);

        // Ignore accidental tiny clicks (< 12 DIPs)
        if (w < 12 || h < 12)
        {
            Close();
            return;
        }

        Point topLeftScreenPx = PointToScreen(new Point(x, y));
        Point bottomRightScreenPx = PointToScreen(new Point(x + w, y + h));

        var pixelRect = new System.Drawing.Rectangle(
            (int)Math.Round(topLeftScreenPx.X),
            (int)Math.Round(topLeftScreenPx.Y),
            Math.Max(1, (int)Math.Round(bottomRightScreenPx.X - topLeftScreenPx.X)),
            Math.Max(1, (int)Math.Round(bottomRightScreenPx.Y - topLeftScreenPx.Y)));

        var dipRect = new Rect(Left + x, Top + y, w, h);

        // Hide immediately before capture so the dim overlay never pollutes the OCR screenshot
        Hide();
        var selected = new SelectedScreenRegion(dipRect, pixelRect);
        Close();
        RegionSelected?.Invoke(this, selected);
    }
}
