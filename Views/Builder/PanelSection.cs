using System.Windows;
using System.Windows.Media;
using LeanSQL.Builder;

namespace LeanSQL.Views.Builder;

/// <summary>
/// One section of the right panel: a heading that hides or shows its body. The section keeps the selection of the user for
/// each block. If the user made no selection, a long section is hidden when its block opens.
/// </summary>
internal sealed class PanelSection
{
    /// <summary>If a section has more items than this, it is hidden when its block opens.</summary>
    private const int AutoHideOver = 5;

    private readonly FrameworkElement _body;
    private readonly FrameworkElement _chevron;
    private readonly Dictionary<QueryBlock, bool> _chosen = new();
    private QueryBlock? _block;
    private bool _hidden;

    public PanelSection(FrameworkElement header, FrameworkElement body, FrameworkElement chevron)
    {
        _body = body;
        _chevron = chevron;
        header.MouseLeftButtonUp += (_, _) => Toggle();
    }

    /// <summary>The panel opened <paramref name="block"/>, which has <paramref name="count"/> items in this section.</summary>
    /// <param name="hideEmpty">Also hide the section if it has no items.</param>
    public void Open(QueryBlock block, int count, bool hideEmpty = false)
    {
        _block = block;
        Show(hidden: _chosen.TryGetValue(block, out var hidden) ? hidden : count > AutoHideOver || (hideEmpty && count == 0));
    }

    private void Toggle()
    {
        if (_block == null) return;
        Show(!_hidden);
        _chosen[_block] = _hidden;
    }

    private void Show(bool hidden)
    {
        _hidden = hidden;
        _body.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        _chevron.RenderTransform = new RotateTransform(hidden ? -90 : 0);
    }
}
