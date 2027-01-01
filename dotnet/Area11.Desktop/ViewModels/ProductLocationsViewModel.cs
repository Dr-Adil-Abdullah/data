using System.Collections.ObjectModel;
using Area11.Core.Models;
using Area11.Core.Utils;

namespace Area11.Desktop.ViewModels;

/// <summary>One batch at one physical bin, including the Unassigned source choice.</summary>
public sealed class StockLocationSourceOption
{
    public StockLocationSourceOption(int binId, string label, double availableQtyBase)
    {
        BinId = binId;
        Label = label;
        AvailableQtyBase = availableQtyBase;
    }

    public int BinId { get; }
    public string Label { get; }
    public double AvailableQtyBase { get; }
    public string AvailableLabel => $"{AvailableQtyBase:0.###} available";
}

/// <summary>
/// Product Edit → Locations. It reads the live allocation book and sends only an explicit
/// owner transfer to Core; it is not an opening-stock or purchase form.
/// </summary>
// empty-page: delegated - the Locations tab itself shows no-batch, read-error and transfer-status sentences.
public sealed class ProductLocationsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly User _user;
    private readonly int _productId;
    private StockLocationBatch? _selectedBatch;
    private StockLocationBin? _selectedTargetBin;
    private StockLocationCabinet? _selectedCabinet;
    private StockLocationSourceOption? _selectedSourceOption;
    private StockLocationAssignment? _selectedAssignment;
    private string _quantityText = "1";
    private string _baseUnit = "unit";
    private string _statusMessage = string.Empty;
    private bool _isStatusError;

    public ProductLocationsViewModel(AppServices services, User user, int productId)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _productId = productId;
        RefreshCommand = new RelayCommand(Load);
        TransferCommand = new RelayCommand(Transfer);
        Load();
    }

    public ObservableCollection<StockLocationBatch> Batches { get; } = new();
    public ObservableCollection<StockLocationBin> TargetBins { get; } = new();
    public ObservableCollection<StockLocationCabinet> Cabinets { get; } = new();
    public ObservableCollection<StockLocationBin> Bins { get; } = new();
    public ObservableCollection<StockLocationSourceOption> SourceOptions { get; } = new();
    public ObservableCollection<StockLocationAssignment> Assignments { get; } = new();

    public RelayCommand RefreshCommand { get; }
    public RelayCommand TransferCommand { get; }

    public string ProductTitle { get; private set; } = "Product locations";
    public string TotalStockText { get; private set; } = string.Empty;
    public string RemainingUnassignedText { get; private set; } = string.Empty;
    public bool HasNoBatches { get; private set; }
    public bool HasSelectedBatch => SelectedBatch is not null;
    public bool HasSelectedCabinet => SelectedCabinet is not null;
    public bool HasSelectedTargetBin => SelectedTargetBin is not null;
    public bool CanAssign => _user.IsOwner;

    public StockLocationBatch? SelectedBatch
    {
        get => _selectedBatch;
        set
        {
            if (SetProperty(ref _selectedBatch, value))
            {
                OnPropertyChanged(nameof(HasSelectedBatch));
                RebuildSourceOptions();
                RaiseQuantityProperties();
            }
        }
    }

    public StockLocationBin? SelectedTargetBin
    {
        get => _selectedTargetBin;
        set
        {
            if (SetProperty(ref _selectedTargetBin, value))
            {
                OnPropertyChanged(nameof(SelectedBin));
                OnPropertyChanged(nameof(HasSelectedTargetBin));
            }
        }
    }

    public StockLocationCabinet? SelectedCabinet
    {
        get => _selectedCabinet;
        set
        {
            if (SetProperty(ref _selectedCabinet, value))
            {
                OnPropertyChanged(nameof(HasSelectedCabinet));
                RebuildBins();
            }
        }
    }

    public StockLocationBin? SelectedBin
    {
        get => SelectedTargetBin;
        set => SelectedTargetBin = value;
    }

    public StockLocationSourceOption? SelectedSourceOption
    {
        get => _selectedSourceOption;
        set => SetProperty(ref _selectedSourceOption, value);
    }

    public StockLocationAssignment? SelectedAssignment
    {
        get => _selectedAssignment;
        set => SetProperty(ref _selectedAssignment, value);
    }

    public string QuantityText
    {
        get => _quantityText;
        set => SetProperty(ref _quantityText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsStatusError
    {
        get => _isStatusError;
        private set => SetProperty(ref _isStatusError, value);
    }

    public void Load()
    {
        var batchId = SelectedBatch?.BatchId;
        var targetBinId = SelectedTargetBin?.BinId;
        var cabinetId = SelectedCabinet?.CabinetId;
        var result = _services.StockLocations.Get(_user, _productId);
        if (!result.Ok || result.Value is null)
        {
            StatusMessage = result.Error ?? "The product locations could not be loaded.";
            IsStatusError = true;
            return;
        }

        var snapshot = result.Value;
        _baseUnit = snapshot.BaseUnit;
        ProductTitle = snapshot.ProductName;
        Batches.Clear();
        foreach (var batch in snapshot.Batches) Batches.Add(batch);
        TargetBins.Clear();
        Cabinets.Clear();
        foreach (var bin in snapshot.Bins) TargetBins.Add(bin);
        foreach (var cabinet in snapshot.Bins.GroupBy(bin => bin.CabinetId)
                     .Select(group => group.First())
                     .OrderBy(bin => bin.CabinetName))
        {
            Cabinets.Add(new StockLocationCabinet { CabinetId = cabinet.CabinetId, CabinetName = cabinet.CabinetName });
        }
        Assignments.Clear();
        foreach (var assignment in snapshot.Assignments) Assignments.Add(assignment);

        SelectedBatch = Batches.FirstOrDefault(batch => batch.BatchId == batchId) ?? Batches.FirstOrDefault();
        SelectedCabinet = Cabinets.FirstOrDefault(cabinet => cabinet.CabinetId == cabinetId)
            ?? Cabinets.FirstOrDefault();
        RebuildBins();
        SelectedTargetBin = TargetBins.FirstOrDefault(bin => bin.BinId == targetBinId)
            ?? Bins.FirstOrDefault();
        HasNoBatches = Batches.Count == 0;
        TotalStockText = $"Total stock: {snapshot.TotalStockLabel} · Unassigned: {snapshot.UnassignedStockLabel}";
        OnPropertyChanged(nameof(ProductTitle));
        OnPropertyChanged(nameof(TotalStockText));
        OnPropertyChanged(nameof(HasNoBatches));
        OnPropertyChanged(nameof(HasSelectedBatch));
        OnPropertyChanged(nameof(HasSelectedCabinet));
        OnPropertyChanged(nameof(HasSelectedTargetBin));
        OnPropertyChanged(nameof(CanAssign));
        RaiseQuantityProperties();
        StatusMessage = Batches.Count == 0
            ? "No active batch exists for this product. Receive stock first; this screen does not open stock."
            : "Choose a batch, source, Cabinet and Bin. Unassigned is the default source.";
        IsStatusError = false;
    }

    private void RebuildBins()
    {
        var previousBinId = SelectedTargetBin?.BinId;
        Bins.Clear();
        if (SelectedCabinet is not null)
        {
            foreach (var bin in TargetBins.Where(bin => bin.CabinetId == SelectedCabinet.CabinetId)
                         .OrderBy(bin => bin.RowNumber).ThenBy(bin => bin.ColumnNumber))
            {
                Bins.Add(bin);
            }
        }
        SelectedTargetBin = Bins.FirstOrDefault(bin => bin.BinId == previousBinId) ?? Bins.FirstOrDefault();
    }

    private void RebuildSourceOptions()
    {
        var previousBinId = SelectedSourceOption?.BinId ?? 0;
        SourceOptions.Clear();
        if (SelectedBatch is null)
        {
            SelectedSourceOption = null;
            return;
        }

        SourceOptions.Add(new StockLocationSourceOption(0, "Unassigned", SelectedBatch.UnassignedQtyBase));
        foreach (var assignment in Assignments.Where(row => row.BatchId == SelectedBatch.BatchId))
        {
            SourceOptions.Add(new StockLocationSourceOption(assignment.BinId,
                assignment.LocationLabel, assignment.QtyBase));
        }
        SelectedSourceOption = SourceOptions.FirstOrDefault(option => option.BinId == previousBinId)
            ?? SourceOptions.FirstOrDefault();
    }

    private void RaiseQuantityProperties()
    {
        RemainingUnassignedText = SelectedBatch is null
            ? "Select a batch to see its remaining Unassigned quantity."
            : $"Remaining Unassigned: {SelectedBatch.UnassignedQtyBase:0.###} {_baseUnit} · Total in batch: {SelectedBatch.TotalQtyBase:0.###} {_baseUnit}";
        OnPropertyChanged(nameof(RemainingUnassignedText));
    }

    private void Transfer()
    {
        if (!CanAssign)
        {
            StatusMessage = "Only the owner can assign or transfer product locations.";
            IsStatusError = true;
            return;
        }
        if (SelectedBatch is null || SelectedTargetBin is null || SelectedSourceOption is null)
        {
            StatusMessage = "Choose a batch, source and destination Cabinet and Bin first.";
            IsStatusError = true;
            return;
        }
        if (string.IsNullOrWhiteSpace(QuantityText) || !Qty.TryParse(QuantityText, out var quantity)
            || !double.IsFinite(quantity) || quantity <= 0)
        {
            StatusMessage = "Quantity must be a number greater than zero.";
            IsStatusError = true;
            return;
        }

        var batchId = SelectedBatch.BatchId;
        var sourceBinId = SelectedSourceOption.BinId;
        var target = EnsureTargetBin();
        if (target is null) return;

        var result = _services.StockLocations.Transfer(_user, new StockLocationTransferInput
        {
            BatchId = batchId,
            SourceBinId = sourceBinId,
            TargetBinId = target.BinId,
            QuantityBase = quantity
        });
        if (!result.Ok)
        {
            StatusMessage = result.Error ?? "The location transfer could not be saved.";
            IsStatusError = true;
            return;
        }

        Load();
        if (IsStatusError)
        {
            StatusMessage = $"Transferred {quantity:0.###} to {target.FullLabel}, but the location book could not be refreshed. Refresh before another transfer; do not repeat this one.";
            IsStatusError = true;
            return;
        }
        StatusMessage = $"Transferred {quantity:0.###} to {target.FullLabel}. Total stock is unchanged; this is not opening stock.";
        IsStatusError = false;
    }

    /// <summary>
    /// Physical Audit keeps blank cabinet cells transient. A location drop-down can therefore show
    /// a cell with BinId zero; the first real assignment persists that cell, just as Save counts or
    /// Toggle checked does in Physical Audit. No stock is written by this preparation step.
    /// </summary>
    private StockLocationBin? EnsureTargetBin()
    {
        var target = SelectedTargetBin;
        if (target is null) return null;
        if (target.BinId > 0) return target;

        var prepared = _services.PhysicalAudit.EnsureBin(_user, target.CabinetId,
            target.RowNumber, target.ColumnNumber);
        if (!prepared.Ok)
        {
            StatusMessage = prepared.Error ?? "The selected Cabinet and Bin could not be prepared.";
            IsStatusError = true;
            return null;
        }

        var cabinetId = target.CabinetId;
        var rowNumber = target.RowNumber;
        var columnNumber = target.ColumnNumber;
        Load();
        var persisted = TargetBins.FirstOrDefault(bin => bin.BinId > 0
            && bin.CabinetId == cabinetId && bin.RowNumber == rowNumber && bin.ColumnNumber == columnNumber);
        if (persisted is null)
        {
            StatusMessage = "The bin was prepared, but it could not be reloaded. Refresh before trying the transfer again.";
            IsStatusError = true;
            return null;
        }
        SelectedCabinet = Cabinets.FirstOrDefault(cabinet => cabinet.CabinetId == cabinetId);
        SelectedTargetBin = persisted;
        return persisted;
    }
}
