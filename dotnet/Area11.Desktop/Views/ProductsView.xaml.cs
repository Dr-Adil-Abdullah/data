using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Area11.Core.Models;
using Area11.Desktop.ViewModels;

namespace Area11.Desktop.Views;

public partial class ProductsView : UserControl
{
    public ProductsView()
    {
        InitializeComponent();

        // A page that only appears when an alert sent the operator here: the grid is bound by the
        // time Loaded runs, so the row the alert named is brought into view once, quietly.
        Loaded += (_, _) => ScrollToSelectedProduct();
    }

    /// <summary>
    /// Point 2: an alert named one medicine, so the page selects it and brings it into view. The
    /// view-model cannot scroll a grid - only the control that owns the grid can. Nothing is
    /// edited, and a row that is not on screen simply stays unselected instead of scrolling to
    /// an unrelated place.
    /// </summary>
    public void ScrollToSelectedProduct()
    {
        if (ProductGrid.SelectedItem is null)
        {
            return;
        }

        ProductGrid.ScrollIntoView(ProductGrid.SelectedItem);
    }

    /// <summary>
    /// When the alert board sent the operator here, the medicine it named is selected from the
    /// view-model's side - and the selection must also be BROUGHT INTO VIEW, or the owner is told
    /// "showing the medicine" while the grid still sits at the top of the list. Scrolling only
    /// happens while that alert visit is active, so an ordinary search never jumps the list.
    /// </summary>
    private void OnProductSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is ProductsViewModel { ShowBackToAlerts: true })
        {
            Dispatcher.BeginInvoke(new Action(ScrollToSelectedProduct));
        }
    }

    /// <summary>
    /// A box was clicked (owner, 2026-11-30). A DOUBLE click or a RIGHT click asks for the whole
    /// detail; a single left click only selects the medicine, so a stray click never opens a window
    /// and never edits anything.
    ///
    /// The row comes from the box's own DataContext, not from the grid's selection: with boxes there
    /// is no DataGrid under the pointer, and the medicine the person clicked is the one they mean.
    /// </summary>
    private void OnBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not Product product)
        {
            return;
        }

        if (DataContext is ProductsViewModel viewModel)
        {
            viewModel.SelectedProduct = product;
        }

        var rightClick = e.ChangedButton == MouseButton.Right;
        var doubleClick = e.ChangedButton == MouseButton.Left && e.ClickCount == 2;

        // Right-click is the product menu (Close/Open, Assign Location, Edit), not a hidden detail
        // shortcut. A double-click remains the full-detail route.
        if (rightClick || !doubleClick)
        {
            return;
        }

        e.Handled = true;

        if (DataContext is ProductsViewModel opener)
        {
            opener.OpenProductDetailCommand.Execute(product.Id);
        }
    }

    private void OnProductDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Photo/category/company buttons retain their own actions; blank headers and empty grid
        // space do not accidentally edit the previously selected medicine.
        var node = e.OriginalSource as DependencyObject;
        while (node is not null && !ReferenceEquals(node, ProductGrid))
        {
            if (node is ButtonBase) return;
            if (node is DataGridRow { Item: Product product } && DataContext is ProductsViewModel vm)
            {
                vm.SelectedProduct = product;
                vm.EditCommand.Execute(null);
                e.Handled = true;
                return;
            }
            node = node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
    }


    private void OnProductRightClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not ProductsViewModel viewModel) return;
        var node = e.OriginalSource as DependencyObject;
        while (node is not null)
        {
            // Buttons keep their own photo/category/company actions.
            if (node is ButtonBase) return;
            if (node is FrameworkElement { DataContext: Product product })
            {
                viewModel.SelectedProduct = product;
                ShowProductMenu(node, viewModel, product);
                e.Handled = true;
                return;
            }
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
    }

    private void ShowProductMenu(FrameworkElement element, ProductsViewModel viewModel, Product product)
    {
        var menu = new ContextMenu
        {
            DataContext = viewModel,
            PlacementTarget = element,
            Placement = PlacementMode.Mouse
        };
        AddMenuItem(menu, product.Active ? "Close Product" : "Open Product", viewModel.CloseProductCommand, product,
            enabled: viewModel.CanCloseProduct);
        AddMenuItem(menu, "Assign Location", viewModel.AssignLocationCommand, product,
            enabled: viewModel.CanAssignLocation);
        AddMenuItem(menu, "Edit Product", viewModel.EditCommand);
        AddMenuItem(menu, "Full detail", viewModel.OpenProductDetailCommand, product.Id);
        menu.IsOpen = true;
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProductsViewModel viewModel || sender is not Button button) return;
        var menu = new ContextMenu
        {
            DataContext = viewModel,
            PlacementTarget = button,
            Placement = PlacementMode.Bottom
        };
        AddMenuItem(menu, "Refresh", viewModel.RefreshCommand);
        if (viewModel.ShowBackToAlerts) AddMenuItem(menu, "← Back to alert", viewModel.BackToAlertsCommand);
        AddMenuItem(menu, "Photos of this medicine…", viewModel.PhotosCommand);
        AddMenuItem(menu, "Barcodes of this medicine…", viewModel.BarcodesCommand);
        AddMenuItem(menu, "History of this medicine…", viewModel.HistoryCommand);
        if (viewModel.SelectedProduct is { } product)
        {
            AddMenuItem(menu, "Assign Location", viewModel.AssignLocationCommand, product,
                enabled: viewModel.CanAssignLocation);
            AddMenuItem(menu, product.Active ? "Close Product" : "Open Product", viewModel.CloseProductCommand, product,
                enabled: viewModel.CanCloseProduct);
            AddMenuItem(menu, "Full detail", viewModel.OpenProductDetailCommand, product.Id);
        }
        menu.IsOpen = true;
    }

    private static void AddMenuItem(ContextMenu menu, string header, System.Windows.Input.ICommand? command,
        object? parameter = null, bool enabled = true)
    {
        menu.Items.Add(new MenuItem
        {
            Header = header,
            Command = command,
            CommandParameter = parameter,
            IsEnabled = enabled && command is not null
        });
    }
}
