using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using CalorieJournal.Core;
using CalorieJournal.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CalorieJournal.Desktop;

public sealed partial class MainViewModel : ObservableObject, IEntryFoodLookup
{
    private readonly JournalService journal;
    private readonly BackupService backups;
    private readonly EntryFoodSearch entryFoodSearch;
    private bool loading;
    private bool entryDirty;
    private bool foodDirty;
    private bool mealDirty;
    private IntakeEntry? editingEntry;
    private Guid newEntryId = Guid.NewGuid();
    private FoodItem? editingFood;
    private FoodItem? newFoodTemplate;
    private FoodItem? librarySelection;
    private DateTime selectedDate = DateTime.Today;
    private DateTime lastToday = DateTime.Today;
    private DateOnly appliedHistoryFrom = DateOnly.FromDateTime(DateTime.Today.AddDays(-29));
    private DateOnly appliedHistoryTo = DateOnly.FromDateTime(DateTime.Today);
    private string savedSource = "用户录入";
    private Guid? savedFoodId;
    private long? sourceUnitKcal;
    private long? sourceUnitProtein;
    public string DataDirectory { get; }
    public string VersionText => "版本 " + typeof(MainViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion + $" · 数据库 {SqliteJournalStore.SchemaVersion} · 备份格式 {SqliteJournalStore.BackupFormatVersion}";
    public string FoodAttribution => "内置数据来源：USDA FoodData Central / SR Legacy 2018-04 · CC0\n中文名称为应用整理，数值按每100克可食部分。请区分生熟、品牌和实际份量。";
    public ObservableCollection<FoodItem> LibraryFoods { get; } = [];
    public ObservableCollection<MealCategory> AllMeals { get; } = [];
    public ObservableCollection<MealCategory> EntryMeals { get; } = [];
    public ObservableCollection<IntakeEntry> DayEntries { get; } = [];
    public ObservableCollection<DailySummary> HistoryRows { get; } = [];
    public string[] WeightUnits { get; } = ["g", "kg"];

    [ObservableProperty] private string status = "数据只保存在本机。";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string dayTotal = "未记录";
    [ObservableProperty] private string mealTotals = "";
    [ObservableProperty] private IntakeEntry? selectedEntry;
    [ObservableProperty] private MealCategory? entryMeal;
    [ObservableProperty] private DateTime entryDate = DateTime.Today;
    [ObservableProperty] private string entryTime = "";
    [ObservableProperty] private string entryName = "";
    [ObservableProperty] private string entryPreparation = "";
    [ObservableProperty] private string entryNote = "";
    [ObservableProperty] private string directKcal = "";
    [ObservableProperty] private bool weightMode;
    [ObservableProperty] private string weight = "";
    [ObservableProperty] private string weightUnit = "g";
    [ObservableProperty] private string unitKcal = "";
    [ObservableProperty] private string libraryQuery = "";
    [ObservableProperty] private string foodName = "";
    [ObservableProperty] private string foodOriginalName = "";
    [ObservableProperty] private string foodAliases = "";
    [ObservableProperty] private string foodPreparation = "";
    [ObservableProperty] private string foodCategory = "";
    [ObservableProperty] private string foodUnitKcal = "";
    [ObservableProperty] private string foodSourceNote = "";
    [ObservableProperty] private string foodSource = "用户录入";
    private MealCategory? selectedMeal;
    [ObservableProperty] private string mealName = "";
    [ObservableProperty] private string mealOrder = "0";
    [ObservableProperty] private bool mealActive = true;
    [ObservableProperty] private DateTime historyFrom = DateTime.Today.AddDays(-29);
    [ObservableProperty] private DateTime historyTo = DateTime.Today;
    [ObservableProperty] private DailySummary? selectedHistory;
    [ObservableProperty] private int tabIndex;
    public bool NotBusy => !IsBusy;
    public string EntryHeading => editingEntry is null ? "添加摄入" : "修改摄入";
    public string FoodHeading => editingFood is null ? "新增食物" : "编辑食物";
    public string EntrySource => savedSource;
    public string EnergyPreview
    {
        get
        {
            try
            {
                var value = ReadEnergy();
                return $"本项 {value / 10m:0.0} 大卡";
            }
            catch (ValidationException) { return "填写有效数值后显示计算结果"; }
        }
    }

    public DateTime SelectedDate
    {
        get => selectedDate;
        set
        {
            if (value.Date == selectedDate.Date) return;
            if (value.Date > DateTime.Today) { Status = "记录日期不能晚于今天。"; OnPropertyChanged(); return; }
            if (!ConfirmEntryDiscard()) { OnPropertyChanged(); return; }
            SetProperty(ref selectedDate, value.Date);
            ResetEntry();
            RefreshDay();
        }
    }

    public FoodItem? SelectedLibraryFood
    {
        get => librarySelection;
        set
        {
            if (value?.Id == librarySelection?.Id) return;
            if (foodDirty && !Confirm("食物修改尚未保存，是否放弃修改？")) { OnPropertyChanged(); return; }
            SetProperty(ref librarySelection, value);
            LoadFood(value);
        }
    }

    public MealCategory? SelectedMeal
    {
        get => selectedMeal;
        set
        {
            if (value?.Id == selectedMeal?.Id) return;
            if (!loading && mealDirty && !Confirm("放弃未保存的餐次修改？")) { OnPropertyChanged(); return; }
            SetProperty(ref selectedMeal, value); LoadMeal(value);
        }
    }

    public IRelayCommand PreviousDayCommand { get; }
    public IRelayCommand NextDayCommand { get; }
    public IRelayCommand TodayCommand { get; }
    public IRelayCommand NewEntryCommand { get; }
    public IRelayCommand EditEntryCommand { get; }
    public IRelayCommand CopyEntryCommand { get; }
    public IRelayCommand DeleteEntryCommand { get; }
    public IRelayCommand SaveEntryCommand { get; }
    public IRelayCommand ClearFoodCommand { get; }
    public IRelayCommand NewFoodCommand { get; }
    public IRelayCommand SaveFoodCommand { get; }
    public IRelayCommand DeleteFoodCommand { get; }
    public IRelayCommand UseFoodCommand { get; }
    public IRelayCommand NewMealCommand { get; }
    public IRelayCommand SaveMealCommand { get; }
    public IRelayCommand LoadHistoryCommand { get; }
    public IRelayCommand OpenHistoryDayCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IRelayCommand OpenImportCommand { get; }
    public IRelayCommand OpenFoodLookupCommand { get; }
    public IRelayCommand OpenWeightConversionCommand { get; }
    public IRelayCommand OpenTemplatesCommand { get; }

    public MainViewModel(JournalService journal, BackupService backups, string dataDirectory)
    {
        this.journal = journal; this.backups = backups; DataDirectory = dataDirectory;
        entryFoodSearch = new(journal, new FoodLookupService(Path.Combine(AppContext.BaseDirectory, "data", "lookup"), Path.Combine(DataDirectory, "lookup")));
        PreviousDayCommand = new RelayCommand(() => Run(() => SelectedDate = SelectedDate.AddDays(-1)), () => SelectedDate.Date > DateTime.MinValue.Date);
        NextDayCommand = new RelayCommand(() => Run(() => SelectedDate = SelectedDate.AddDays(1)), () => SelectedDate.Date < DateTime.Today);
        TodayCommand = new RelayCommand(() => Run(() => SelectedDate = DateTime.Today));
        NewEntryCommand = new RelayCommand(() => Run(() => { if (ConfirmEntryDiscard()) { entryDirty = false; RefreshClockDate(); ResetEntry(); } }));
        EditEntryCommand = new RelayCommand(() => Run(EditEntry));
        CopyEntryCommand = new RelayCommand(() => Run(() =>
        {
            Validation.Require(SelectedEntry is not null, "请先选择一条摄入记录。");
            if (!ConfirmEntryDiscard()) return;
            LoadEntry(SelectedEntry, true);
            Status = "已复制到今天的新增表单。请核对日期、餐次和数值，再点击保存摄入；原记录保持不变。";
        }));
        SaveEntryCommand = new RelayCommand(() => Run(SaveEntry));
        DeleteEntryCommand = new RelayCommand(() => Run(() => DeleteEntry(SelectedEntry)));
        ClearFoodCommand = new RelayCommand(DetachEntryFood);
        NewFoodCommand = new RelayCommand(() => Run(() =>
        {
            if (foodDirty && !Confirm("放弃未保存的食物修改？")) return;
            librarySelection = null; OnPropertyChanged(nameof(SelectedLibraryFood)); LoadFood(null);
        }));
        SaveFoodCommand = new RelayCommand(() => Run(SaveFood));
        DeleteFoodCommand = new RelayCommand(() => Run(() =>
        {
            Validation.Require(editingFood is not null, "请先选择一个食物。");
            if (!Confirm($"删除“{editingFood.Name}”？历史摄入会保留。")) return;
            journal.DeleteFood(editingFood); foodDirty = false; librarySelection = null;
            LoadFood(null); RefreshFoods(); Status = "食物已删除，历史记录保持不变。";
        }));
        UseFoodCommand = new RelayCommand(() => Run(() =>
        {
            Validation.Require(SelectedLibraryFood is not null, "请先选择一个食物。");
            Validation.Require(!foodDirty, "请先保存或取消食物修改，再引用食物库条目。");
            if (SheetMode) { AddSheetFood(SelectedLibraryFood!); return; }
            if (!ConfirmEntryDiscard()) return;
            ResetEntry(); UseFood(SelectedLibraryFood!); TabIndex = 0;
        }));
        NewMealCommand = new RelayCommand(() =>
        {
            if (mealDirty && !Confirm("放弃未保存的餐次修改？")) return;
            loading = true; SelectedMeal = null; MealName = ""; MealOrder = (AllMeals.Count + 1).ToString(CultureInfo.InvariantCulture); MealActive = true; loading = false; mealDirty = false;
        });
        SaveMealCommand = new RelayCommand(() => Run(() =>
        {
            Validation.Require(int.TryParse(MealOrder, out var order), "顺序须为整数。");
            journal.SaveMeal(new MealCategory { Id = SelectedMeal?.Id ?? Guid.NewGuid(), Name = MealName, SortOrder = order, IsActive = MealActive });
            mealDirty = false;
            RefreshMeals(); Status = "餐次已保存；历史记录保留原餐次名称。";
            if (SheetMode) RefreshSheet();
        }));
        LoadHistoryCommand = new RelayCommand(() => Run(LoadHistory));
        OpenHistoryDayCommand = new RelayCommand(() => Run(() =>
        {
            Validation.Require(SelectedHistory is not null, "请先选择一天。");
            if (SheetMode) { OpenSheetDate(SelectedHistory.Date); TabIndex = 0; return; }
            SelectedDate = SelectedHistory.Date.ToDateTime(TimeOnly.MinValue); TabIndex = 0;
        }));
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync);
        OpenImportCommand = new RelayCommand(() => Run(() =>
        {
            if (entryDirty || foodDirty || mealDirty || HasSheetDrafts) { Status = "请先保存或取消摄入表单/表格、食物或餐次草稿，再导入历史记录。"; return; }
            var viewModel = new ImportViewModel(journal, backups);
            new ImportWindow(viewModel) { Owner = Application.Current.MainWindow }.ShowDialog();
            if (!viewModel.Imported) return;
            RefreshDay(); RefreshHistory();
            Status = "历史记录已导入；导入前备份：" + viewModel.RecoveryPath;
        }));
        OpenFoodLookupCommand = new RelayCommand(() => Run(() =>
        {
            var lookup = new FoodLookupViewModel(new FoodLookupService(Path.Combine(AppContext.BaseDirectory, "data", "lookup"), Path.Combine(DataDirectory, "lookup")));
            var window = new FoodLookupWindow(lookup) { Owner = Application.Current.MainWindow };
            window.ShowDialog();
            if (window.Chosen is not null) ApplyFoodReference(window.Chosen);
        }));
        OpenWeightConversionCommand = new RelayCommand(() => Run(() =>
        {
            Validation.Require(WeightMode, "请先勾选按重量计算，并填写每100克大卡。");
            var model = new WeightConversionViewModel(journal, savedFoodId, ReadUnitKcal(), weightCalculation, ReadEntryKilojoules());
            var window = new WeightConversionWindow(model, journal) { Owner = Application.Current.MainWindow };
            window.ShowDialog();
            if (window.Result is not null) ApplyWeightCalculation(window.Result);
        }));
        OpenTemplatesCommand = new RelayCommand(() => Run(() =>
        {
            if (entryDirty || foodDirty || mealDirty || HasSheetDrafts) { Status = "请先保存或取消摄入表单/表格、食物或餐次草稿，再打开餐食模板。"; return; }
            var model = new TemplateViewModel(journal, SelectedDate);
            new TemplateWindow(model) { Owner = Application.Current.MainWindow }.ShowDialog();
            if (!model.SavedAnyBatch) return;
            RefreshDay(); RefreshHistory(); Status = "餐食已保存，当日与历史列表已更新。";
        }));
        InitializeSheet();
        InitializeSettings();
        InitializeBody();
        InitializeBrowse();
        InitializeStatistics();
        InitializePersonal();
        RefreshMeals(); RefreshFoods(); ResetEntry(); RefreshDay(); RefreshHistory(); LoadFood(null);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy)) OnPropertyChanged(nameof(NotBusy));
        if (e.PropertyName == nameof(SelectedDate)) { NextDayCommand?.NotifyCanExecuteChanged(); PreviousDayCommand?.NotifyCanExecuteChanged(); }
        if (e.PropertyName is nameof(Weight) or nameof(WeightUnit) or nameof(UnitKcal) or nameof(DirectKcal) or nameof(WeightMode) or nameof(EntryEnergyUnit) or nameof(DirectEnergyUnit))
            OnPropertyChanged(nameof(EnergyPreview));
        if (e.PropertyName is nameof(Weight) or nameof(WeightUnit) or nameof(WeightMode) or nameof(UnitProtein) or nameof(DirectProtein)) OnPropertyChanged(nameof(ProteinPreview));
        if (e.PropertyName is nameof(Weight) or nameof(WeightUnit) or nameof(WeightMode) or nameof(UnitFat) or nameof(UnitCarbs) or nameof(DirectFat) or nameof(DirectCarbs)) OnPropertyChanged(nameof(FatCarbsPreview));
        if (e.PropertyName == nameof(WeightMode)) OnPropertyChanged(nameof(DirectProteinEnabled));
        if (e.PropertyName is nameof(UnitKcal) or nameof(EntryEnergyUnit)) OnPropertyChanged(nameof(UnitEnergyPreview));
        if (e.PropertyName is nameof(EntryDate) or nameof(EntryMeal) or nameof(EntryName) or nameof(Weight) or nameof(UnitKcal) or nameof(DirectKcal) or nameof(WeightMode)) EntryValidationMessage = "";
        if (e.PropertyName is nameof(FoodUnitKcal) or nameof(FoodEnergyUnit)) OnPropertyChanged(nameof(FoodEnergyPreview));
        if (loading) return;
        if (e.PropertyName == nameof(EntryName) && (savedFoodId is not null || FoodReferenceHit.IsIntakeReference(savedSource))) DetachEntryFood();
        TrackWeightChange(e.PropertyName);
        if (e.PropertyName is nameof(EntryEnergyUnit) or nameof(DirectEnergyUnit) or nameof(UnitProtein) or nameof(DirectProtein) or nameof(UnitFat) or nameof(UnitCarbs) or nameof(DirectFat) or nameof(DirectCarbs)) entryDirty = true;
        if (e.PropertyName is nameof(FoodEnergyUnit) or nameof(FoodProtein) or nameof(FoodFat) or nameof(FoodCarbs)) foodDirty = true;
        if (e.PropertyName is nameof(EntryDate) or nameof(EntryMeal) or nameof(EntryTime) or nameof(EntryName) or nameof(EntryPreparation) or nameof(EntryNote) or nameof(DirectKcal) or nameof(Weight) or nameof(WeightUnit) or nameof(UnitKcal) or nameof(WeightMode)) entryDirty = true;
        if (e.PropertyName is nameof(FoodName) or nameof(FoodAliases) or nameof(FoodPreparation) or nameof(FoodCategory) or nameof(FoodUnitKcal) or nameof(FoodSourceNote)) foodDirty = true;
        if (e.PropertyName is nameof(MealName) or nameof(MealOrder) or nameof(MealActive)) mealDirty = true;
    }

    partial void OnLibraryQueryChanged(string value) => Run(() => Fill(LibraryFoods, journal.Foods(value)));
    partial void OnTabIndexChanged(int value)
    {
        if (value == 2) Run(RefreshHistory);
        if (value == 4) Run(RefreshStatistics);
        if (value == 5) Run(RefreshPersonal);
        if (value == 0 && SheetMode) Run(RefreshSheet);
    }
    EntryFoodSearchResult IEntryFoodLookup.Suggest(string query) => entryFoodSearch.Find(query);
    void IEntryFoodLookup.ReportLookupError(string message) => Status = "查库未完成：" + message;
    void IEntryFoodLookup.UseSuggestion(EntryFoodSuggestion suggestion)
    {
        if (suggestion.LibraryFood is { } food) UseFood(food);
        else ApplyEntryFood(suggestion.CreateReferenceDraft(), null, suggestion.Reference!.IntakeSource);
    }

    private void DetachEntryFood()
    {
        savedFoodId = null; sourceUnitKcal = null; sourceUnitProtein = null;
        sourceUnitMacros = null;
        savedSource = "用户录入"; entryDirty = true;
        OnPropertyChanged(nameof(EntrySource));
    }

    public void UseFood(FoodItem value)
    {
        Validation.Require(journal.Foods().Contains(value), "食物资料已更改或删除，请重新搜索。");
        ApplyEntryFood(value, value.Id, value.SourceSummary + " " + value.SourceUrl);
    }

    private void ApplyEntryFood(FoodItem value, Guid? foodId, string source)
    {
        SetWeightCalculation(null);
        var wasLoading = loading; loading = true;
        try
        {
            EntryName = value.Name; EntryPreparation = value.Preparation;
            EntryEnergyUnit = value.KilojoulesPer100gHundredths is null ? "大卡" : "kJ";
            UnitKcal = ((value.KilojoulesPer100gHundredths ?? value.KcalPer100gHundredths) / 100m).ToString("0.00", CultureInfo.InvariantCulture);
            UnitProtein = value.ProteinPer100gHundredths is { } protein ? (protein / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "";
            UnitFat = FatCarbInput.Format(value.MacrosPer100g?.FatHundredths);
            UnitCarbs = FatCarbInput.Format(value.MacrosPer100g?.CarbohydrateHundredths);
            WeightMode = true;
        }
        finally { loading = wasLoading; }
        entryDirty = true;
        savedFoodId = foodId; savedSource = source;
        sourceUnitKcal = value.KcalPer100gHundredths;
        sourceUnitProtein = value.ProteinPer100gHundredths;
        sourceUnitMacros = value.MacrosPer100g;
        OnPropertyChanged(nameof(EntrySource));
    }
    private void LoadMeal(MealCategory? value)
    {
        var wasLoading = loading; loading = true;
        MealName = value?.Name ?? ""; MealOrder = (value?.SortOrder ?? 0).ToString(CultureInfo.InvariantCulture); MealActive = value?.IsActive ?? true;
        loading = wasLoading; mealDirty = false;
    }

    private static bool Confirm(string text)
    {
        return MessageBox.Show(text, "请确认", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
    private bool ConfirmEntryDiscard() => !entryDirty || Confirm("摄入内容尚未保存，是否放弃修改？");
    public bool CanClose() => (!entryDirty && !HasSheetDrafts && !foodDirty && !mealDirty && !settingsDirty && !bodyDirty && !goalDirty && !exerciseDirty) || Confirm("有未保存的内容（包括表格空行），是否放弃并关闭？");

    public void RefreshClockDate()
    {
        if (DateTime.Today == lastToday) return;
        if (!entryDirty && editingEntry is null && SelectedDate.Date == lastToday)
        {
            selectedDate = DateTime.Today; OnPropertyChanged(nameof(SelectedDate)); ResetEntry(); RefreshDay();
        }
        lastToday = DateTime.Today;
        OnPropertyChanged(nameof(TodayDate));
        RefreshStatistics();
        RefreshPersonal();
        NextDayCommand.NotifyCanExecuteChanged();
    }

    private static bool Expected(Exception ex) => ex is ValidationException or IOException or UnauthorizedAccessException or JsonException or Microsoft.Data.Sqlite.SqliteException;
    private void Run(Action work)
    {
        if (IsBusy) return;
        try { work(); }
        catch (Exception ex) when (Expected(ex)) { Status = "操作未完成：" + ex.Message; }
    }

    private async Task WorkAsync(Action work, Action after)
    {
        if (IsBusy) return;
        IsBusy = true; Status = "正在处理，请稍候…";
        try { await Task.Run(work); after(); }
        catch (Exception ex) when (Expected(ex)) { Status = "操作未完成：" + ex.Message; }
        finally { IsBusy = false; }
    }

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> values) { target.Clear(); foreach (var value in values) target.Add(value); }
    private void RefreshFoods() => Fill(LibraryFoods, journal.Foods(LibraryQuery));
    private void RefreshMeals()
    {
        var wasLoading = loading; loading = true;
        try
        {
            var id = EntryMeal?.Id;
            var latest = journal.Meals();
            // 重置摄入表单时不重建未变化的餐次列表，以保留另一页面正在编辑的内容。
            if (!AllMeals.SequenceEqual(latest)) Fill(AllMeals, latest);
            var choices = latest.Where(x => x.IsActive || x.Id == editingEntry?.MealCategoryId).ToArray();
            if (!EntryMeals.SequenceEqual(choices)) Fill(EntryMeals, choices);
            EntryMeal = EntryMeals.FirstOrDefault(x => x.Id == id) ?? EntryMeals.FirstOrDefault();
        }
        finally { loading = wasLoading; }
    }

    private void RefreshDay()
    {
        var rows = journal.Entries(DateOnly.FromDateTime(SelectedDate));
        Fill(DayEntries, rows);
        DayProteinText = Nutrition.ProteinSummary(rows);
        DayFatCarbsText = rows.Length == 0 ? "" : FatCarbs.Summarize(rows);
        DayTotal = rows.Length == 0 ? "未记录" : $"{rows.Sum(x => x.EnergyKcalTenths) / 10m:0.0} 大卡 · {rows.Length} 项";
        MealTotals = string.Join("    ", rows.GroupBy(x => x.MealNameSnapshot).Select(x => $"{x.Key} {x.Sum(e => e.EnergyKcalTenths) / 10m:0.0}"));
        Fill(DayMeals, journal.MealsForDay(DateOnly.FromDateTime(SelectedDate)));
        DayGoalText = journal.CompareGoal(DateOnly.FromDateTime(SelectedDate)).Description;
    }

    private void RefreshHistory()
    {
        Fill(HistoryRows, journal.History(appliedHistoryFrom, appliedHistoryTo));
        if (TabIndex == 2 && HistoryViewIndex == 1) RefreshFoodHistory();
        if (ContinuousMode) RefreshBrowse();
        if (SheetMode) RefreshSheet();
        RefreshStatistics();
        if (SaveGoalCommand is not null) RefreshGoalComparison();
    }

    private void LoadHistory()
    {
        var from = DateOnly.FromDateTime(HistoryFrom);
        var to = DateOnly.FromDateTime(HistoryTo);
        var rows = journal.History(from, to);
        // 只有查询成功才采用新区间；尚未提交或无效的筛选不影响摄入保存后的刷新。
        appliedHistoryFrom = from; appliedHistoryTo = to;
        Fill(HistoryRows, rows);
        Status = $"已查询 {from:yyyy-MM-dd} 至 {to:yyyy-MM-dd}。";
    }

    private void ResetEntry()
    {
        loading = true;
        var mealId = EntryMeal?.Id;
        editingEntry = null; savedFoodId = null; sourceUnitKcal = null; sourceUnitProtein = null; savedSource = "用户录入";
        sourceUnitMacros = null;
        EntryDateInputValid = true; EntryValidationMessage = "";
        EntryDate = SelectedDate; EntryTime = ""; EntryName = ""; EntryPreparation = ""; EntryNote = "";
        DirectKcal = ""; Weight = ""; UnitKcal = ""; WeightUnit = "g"; WeightMode = journal.Settings().DefaultWeightMode; SetWeightCalculation(null);
        EntryEnergyUnit = "大卡"; DirectEnergyUnit = "大卡"; UnitProtein = ""; DirectProtein = "";
        UnitFat = UnitCarbs = DirectFat = DirectCarbs = "";
        RefreshMeals(); EntryMeal = EntryMeals.FirstOrDefault(x => x.Id == mealId) ?? EntryMeals.FirstOrDefault();
        newEntryId = Guid.NewGuid(); loading = false; entryDirty = false;
        OnPropertyChanged(nameof(EntryHeading)); OnPropertyChanged(nameof(EntrySource));
    }

    private void EditEntry()
    {
        Validation.Require(SelectedEntry is not null, "请先选择一条摄入记录。");
        if (!ConfirmEntryDiscard()) return;
        LoadEntry(SelectedEntry, false);
    }

    private void DeleteEntry(IntakeEntry? row)
    {
        Validation.Require(row is not null, "请先选择一条摄入记录。");
        if (!Confirm($"删除{row.EntryDate:yyyy-MM-dd}的“{row.FoodNameSnapshot}”这条记录？")) return;
        journal.DeleteEntry(row.Id);
        if (editingEntry?.Id == row.Id) ResetEntry();
        RefreshDay(); RefreshHistory(); Status = "已删除指定摄入记录。";
    }

    private void LoadEntry(IntakeEntry row, bool asNew)
    {
        var missingFood = asNew && row.FoodId is not null && !journal.Foods().Any(x => x.Id == row.FoodId);
        loading = true;
        try
        {
            editingEntry = asNew ? null : row;
            if (asNew) newEntryId = Guid.NewGuid();
            savedFoodId = missingFood ? null : row.FoodId;
            sourceUnitKcal = row.KcalPer100gHundredthsSnapshot;
            sourceUnitProtein = row.ProteinPer100gHundredthsSnapshot;
            sourceUnitMacros = row.MacrosPer100gSnapshot;
            savedSource = row.SourceSnapshot + (missingFood ? " · 复制历史快照（原食物已删除，未关联食物库）" : "");
            RefreshMeals();
            EntryMeal = asNew
                ? EntryMeals.FirstOrDefault(x => x.Id == row.MealCategoryId) ?? EntryMeals.First()
                : EntryMeals.Single(x => x.Id == row.MealCategoryId);
            EntryDate = asNew ? DateTime.Today : row.EntryDate.ToDateTime(TimeOnly.MinValue);
            EntryTime = asNew ? "" : row.LocalTime;
            EntryName = row.FoodNameSnapshot; EntryPreparation = row.PreparationSnapshot; EntryNote = row.Note;
            WeightMode = row.InputMode == "weight"; DirectKcal = row.EnergyKcal.ToString("0.0", CultureInfo.InvariantCulture);
            Weight = (row.WeightGramsTenths / 10m)?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";
            UnitKcal = (row.KcalPer100gHundredthsSnapshot / 100m)?.ToString("0.00", CultureInfo.InvariantCulture) ?? ""; WeightUnit = "g";
            EntryEnergyUnit = row.InputMode == "weight" && row.KilojoulesHundredthsSnapshot is not null ? "kJ" : "大卡";
            DirectEnergyUnit = row.InputMode == "direct" && row.KilojoulesHundredthsSnapshot is not null ? "kJ" : "大卡";
            if (row.KilojoulesHundredthsSnapshot is { } kj) { if (row.InputMode == "weight") UnitKcal = (kj / 100m).ToString("0.00", CultureInfo.InvariantCulture); else DirectKcal = (kj / 100m).ToString("0.00", CultureInfo.InvariantCulture); }
            UnitProtein = row.ProteinPer100gHundredthsSnapshot is { } proteinUnit ? (proteinUnit / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "";
            DirectProtein = row.ProteinGramsHundredths is { } protein ? (protein / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "";
            UnitFat = FatCarbInput.Format(row.MacrosPer100gSnapshot?.FatHundredths);
            UnitCarbs = FatCarbInput.Format(row.MacrosPer100gSnapshot?.CarbohydrateHundredths);
            DirectFat = FatCarbInput.Format(row.Macros?.FatHundredths);
            DirectCarbs = FatCarbInput.Format(row.Macros?.CarbohydrateHundredths);
            SetWeightCalculation(row.WeightCalculation);
            entryDirty = asNew;
        }
        finally { loading = false; }
        OnPropertyChanged(nameof(EntryHeading)); OnPropertyChanged(nameof(EntrySource));
    }

    private long ReadWeight()
    {
        return WeightCalculator.Grams(Validation.Number(Weight, "重量"), WeightUnit, "重量（克）");
    }
    private long ReadUnitKcal() => IsKilojoules(EntryEnergyUnit) ? Nutrition.UnitKcal(Nutrition.Kilojoules(Validation.Number(UnitKcal, "每100克千焦"), 10000m)) : Validation.Scaled(Validation.Number(UnitKcal, "每100克大卡"), 100, 0, 10000, "每100克大卡");
    private long ReadEnergy() => WeightMode ? Nutrition.Energy(ReadWeight(), ReadUnitKcal(), ReadEntryKilojoules())
        : IsKilojoules(DirectEnergyUnit) ? Nutrition.DirectKcal(ReadEntryKilojoules()!.Value) : Validation.Scaled(Validation.Number(DirectKcal, "本项大卡"), 10, 0, 99999.9m, "本项大卡");

    private void SaveEntry()
    {
        ValidateRequiredEntryFields();
        Validation.Require(EntryMeal is not null, "请选择餐次。");
        Validation.Require(ProteinEnabled || editingEntry?.ProteinGramsHundredths is null || WeightMode == (editingEntry.InputMode == "weight"), "此记录已有蛋白质，切换录入方式前请在设置启用蛋白质。");
        Validation.Require(ProteinEnabled || editingEntry?.ProteinGramsHundredths is null || (EntryName == editingEntry.FoodNameSnapshot && EntryPreparation == editingEntry.PreparationSnapshot && savedFoodId == editingEntry.FoodId && savedSource == editingEntry.SourceSnapshot), "此记录已有蛋白质，修改食物名称或来源前请在设置启用蛋白质，以核对营养资料。");
        var source = savedSource;
        var hasSource = savedFoodId is not null || FoodReferenceHit.IsIntakeReference(source);
        var unitMacros = WeightMode ? FatCarbInput.Read(UnitFat, UnitCarbs, true) : null;
        var macros = WeightMode ? FatCarbs.ForWeight(ReadWeight(), unitMacros) : FatCarbInput.Read(DirectFat, DirectCarbs, false);
        if (sourceUnitKcal is not null && WeightMode && ReadUnitKcal() != sourceUnitKcal && !source.Contains("本次单位热量已调整", StringComparison.Ordinal)) source += " · 本次单位热量已调整";
        if (hasSource && WeightMode && ProteinEnabled && ReadUnitProtein() != sourceUnitProtein && !source.Contains("本次单位蛋白质已调整", StringComparison.Ordinal)) source += " · 本次单位蛋白质已调整";
        if (hasSource && WeightMode && unitMacros != sourceUnitMacros && !source.Contains("本次单位脂肪或碳水已调整", StringComparison.Ordinal)) source += " · 本次单位脂肪或碳水已调整";
        if (hasSource && !WeightMode && !source.Contains("本项直接录入", StringComparison.Ordinal)) source += " · 本项直接录入，请核对热量及营养克数";
        var entry = new IntakeEntry
        {
            Id = editingEntry?.Id ?? newEntryId, EntryDate = DateOnly.FromDateTime(EntryDate), LocalTime = EntryTime.Trim(),
            MealCategoryId = EntryMeal.Id,
            MealNameSnapshot = editingEntry?.MealCategoryId == EntryMeal.Id ? editingEntry.MealNameSnapshot : EntryMeal.Name,
            FoodId = savedFoodId, FoodNameSnapshot = EntryName, PreparationSnapshot = EntryPreparation,
            InputMode = WeightMode ? "weight" : "direct", WeightGramsTenths = WeightMode ? ReadWeight() : null,
            KcalPer100gHundredthsSnapshot = WeightMode ? ReadUnitKcal() : null, EnergyKcalTenths = ReadEnergy(),
            WeightCalculation = WeightMode ? weightCalculation : null,
            KilojoulesHundredthsSnapshot = ReadEntryKilojoules(), ProteinGramsHundredths = ReadProtein(),
            ProteinPer100gHundredthsSnapshot = WeightMode ? ReadUnitProtein() : null,
            MacrosPer100gSnapshot = unitMacros, Macros = macros,
            Note = EntryNote, SourceSnapshot = source, CreatedAtUtc = editingEntry?.CreatedAtUtc ?? DateTimeOffset.UtcNow
        };
        if (!SaveWithFoodPolicy(entry, out var foodMessage, out var foodAdded)) { Status = "已取消保存，草稿保留。"; return; }
        if (foodAdded && !foodDirty) RefreshFoods();
        entryDirty = false;
        if (SelectedDate.Date != EntryDate.Date) { selectedDate = EntryDate.Date; OnPropertyChanged(nameof(SelectedDate)); }
        ResetEntry(); RefreshDay(); RefreshHistory();
        Status = ContinuousMode && (entry.EntryDate < appliedBrowseFrom || entry.EntryDate > appliedBrowseTo)
            ? "摄入已保存；日期在当前连续列表区间外，可调整查询区间查看。"
            : "摄入已保存，可以继续添加下一项。";
        if (foodMessage.Length > 0) Status += " " + foodMessage;
    }

    private void LoadFood(FoodItem? value)
    {
        loading = true; editingFood = value; newFoodTemplate = null;
        FoodName = value?.Name ?? ""; FoodOriginalName = value?.OriginalName ?? ""; FoodAliases = value?.Aliases ?? "";
        FoodPreparation = value?.Preparation ?? ""; FoodCategory = value?.Category ?? "";
        FoodUnitKcal = value?.KcalPer100g.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
        FoodEnergyUnit = value?.KilojoulesPer100gHundredths is null ? "大卡" : "kJ";
        if (value?.KilojoulesPer100gHundredths is { } kj) FoodUnitKcal = (kj / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        FoodProtein = value?.ProteinPer100gHundredths is { } protein ? (protein / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "";
        FoodFat = FatCarbInput.Format(value?.MacrosPer100g?.FatHundredths);
        FoodCarbs = FatCarbInput.Format(value?.MacrosPer100g?.CarbohydrateHundredths);
        FoodSourceNote = value?.SourceNote ?? ""; FoodSource = value is null ? "用户录入" : value.SourceSummary + " " + value.SourceUrl;
        loading = false; foodDirty = false; OnPropertyChanged(nameof(FoodHeading));
    }

    public void ApplyFoodReference(FoodReferenceHit hit)
    {
        if (foodDirty && !Confirm("食物修改尚未保存，是否放弃修改并带入所选资料？")) return;
        var template = hit.CreateFood();
        LoadFood(template); editingFood = null; newFoodTemplate = template;
        librarySelection = null; OnPropertyChanged(nameof(SelectedLibraryFood)); OnPropertyChanged(nameof(FoodHeading));
        foodDirty = true;
        Status = "已带入新增食物，尚未保存。请核对名称、加工状态和每100克大卡，再点击保存食物。" +
            (template.Name.Length > 100 || template.Preparation.Length > 200 ? " 原文较长，请将名称缩短至100字、加工状态缩短至200字；原始名称及来源继续保留。" : "");
    }

    private void SaveFood()
    {
        if (editingFood is null && journal.Foods().Any(x => x.Name.Equals(FoodName.Trim(), StringComparison.OrdinalIgnoreCase)) && !Confirm("已有同名食物，是否仍新增为独立条目？")) return;
        var food = (editingFood ?? newFoodTemplate ?? new FoodItem { Id = Guid.NewGuid(), Name = "", KcalPer100gHundredths = 0 }) with
        {
            Name = FoodName, Aliases = FoodAliases, Preparation = FoodPreparation, Category = FoodCategory,
            KcalPer100gHundredths = ReadFoodUnitKcal(), ProteinPer100gHundredths = ReadOptionalProtein(FoodProtein, 100m, "每100克蛋白质"),
            MacrosPer100g = FatCarbInput.Read(FoodFat, FoodCarbs, true),
            KilojoulesPer100gHundredths = IsKilojoules(FoodEnergyUnit) ? Nutrition.Kilojoules(Validation.Number(FoodUnitKcal, "食物每100克千焦"), 10000m) : null,
            SourceNote = FoodSourceNote, UserModified = true
        };
        journal.SaveFood(food); foodDirty = false;
        librarySelection = null; LoadFood(null); RefreshFoods(); Status = "食物已保存，历史摄入数值保持不变。";
    }

    private async Task ExportAsync()
    {
        var dialog = new SaveFileDialog { Title = "导出完整备份（请选择新文件名）", Filter = "完整备份|*.calorie-backup.json", FileName = $"热量备份_{DateTime.Now:yyyyMMdd_HHmmss}.calorie-backup.json", InitialDirectory = DataDirectory };
        if (dialog.ShowDialog() != true) return;
        await WorkAsync(() => backups.Export(dialog.FileName), () => Status = "完整备份已导出：" + dialog.FileName);
    }

    private async Task RestoreAsync()
    {
        if (entryDirty || HasSheetDrafts || foodDirty || mealDirty || settingsDirty || bodyDirty || goalDirty || exerciseDirty) { Status = "请先保存或取消正在编辑的摄入表单/表格、食物、餐次、身体记录、目标、锻炼或设置内容，再恢复备份。"; return; }
        var dialog = new OpenFileDialog { Title = "选择完整备份", Filter = "完整备份|*.calorie-backup.json", InitialDirectory = DataDirectory };
        if (dialog.ShowDialog() != true) return;
        JournalSnapshot? snapshot = null;
        await WorkAsync(() => snapshot = backups.Inspect(dialog.FileName), () => Status = "备份校验完成。");
        if (snapshot is null) return;
        if (!Confirm($"将完整替换当前数据。\n备份时间：{snapshot.ExportedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n食物 {snapshot.Foods.Length} 项，餐次 {snapshot.Meals.Length} 项，摄入 {snapshot.Entries.Length} 项，份量 {snapshot.Portions?.Length ?? 0} 项，模板 {snapshot.Templates?.Length ?? 0} 项，批次 {snapshot.TemplateBatches?.Length ?? 0} 项，身体记录 {snapshot.BodyMeasurements?.Length ?? 0} 项，目标 {snapshot.IntakeGoals?.Length ?? 0} 项，锻炼 {snapshot.Exercises?.Length ?? 0} 项。\n摄入中已填蛋白质 {snapshot.Entries.Count(x => x.ProteinGramsHundredths is not null)} 项，原始千焦 {snapshot.Entries.Count(x => x.KilojoulesHundredthsSnapshot is not null)} 项。\n" + (snapshot.FormatVersion < 7 ? "旧格式缺少的新类型/蛋白质/千焦原值恢复后为空，未含设置时采用默认；当前全部资料先归档。\n" : "全部身体记录、目标、锻炼、营养字段和录入设置也将恢复。\n") + "现有数据会先自动备份，是否恢复？")) return;
        var recoveryPath = "";
        await WorkAsync(() => recoveryPath = backups.Restore(snapshot), () =>
        {
            LoadSettings(); LoadBody(null); RefreshBody(); LoadGoal(null); LoadExercise(null); RefreshPersonal(); RefreshMeals(); RefreshFoods(); ResetEntry(); RefreshDay(); RefreshHistory();
            Status = "已恢复。恢复前数据保存在：" + recoveryPath;
        });
    }
}
