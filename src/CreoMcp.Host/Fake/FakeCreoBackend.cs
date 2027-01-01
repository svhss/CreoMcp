using CreoMcp.Core;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;
using CreoMcp.Core.Assembly;
using CreoMcp.Core.Mapkeys;
using CreoMcp.Core.Paths;
using CreoMcp.Core.References;
using CreoMcp.Core.Udf;

namespace CreoMcp.Host.Fake;

/// <summary>
/// A backend without Creo, selected with --backend=fake. Used by the stdio tests and for trying the server in
/// Claude Desktop without a Creo session. Keeps a simple in-memory session; follows the same argument checks as
/// the VB API backend. Grows with ICreoBackend.
/// </summary>
public sealed class FakeCreoBackend(WorkFolder workFolder, CreoMcpOptions options) : ICreoBackend
{
    private readonly object _lock = new();
    private readonly List<FakeModel> _models = [];
    private string? _active;

    public string Name => "fake";

    public Task<CreoStatus> GetStatusAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(new CreoStatus
            {
                Backend = Name,
                Connected = true,
                WorkFolder = workFolder.Root,
                CreoWorkingDirectory = workFolder.Root,
                CreoVersion = "fake",
                ActiveModel = _active,
                OpenModelCount = _models.Count,
            });
        }
    }

    public Task<CreoStatus> ReconnectAsync(CancellationToken ct) => GetStatusAsync(ct);

    public Task<ModelList> ListOpenModelsAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(new ModelList { Models = _models.Select(Summarize).ToList(), ActiveModel = _active });
        }
    }

    public Task<ModelResult> OpenModelAsync(string path, CancellationToken ct)
    {
        var full = workFolder.Resolve(path);
        var fileName = CreoFiles.StripVersion(Path.GetFileName(full));
        var kind = CreoFiles.KindOf(fileName)
            ?? throw new CreoException(ErrorCode.InvalidArgument, $"'{path}' is not a part, assembly or drawing file.",
                "open_model opens .prt, .asm and .drw files.");
        if (!CreoFiles.Exists(Path.GetDirectoryName(full)!, fileName))
        {
            throw new CreoException(ErrorCode.ModelNotFound, $"No file {fileName} in the work folder.", "Check the file name.");
        }
        lock (_lock)
        {
            var m = Find(fileName) ?? Add(new FakeModel(fileName.ToLowerInvariant(), kind, workFolder.ToRelative(Path.Combine(Path.GetDirectoryName(full)!, fileName))));
            _active = m.FileName;
            return Task.FromResult(new ModelResult { Model = Summarize(m) });
        }
    }

    public Task<ModelResult> ActivateModelAsync(string fileName, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Find(fileName) ?? throw NotOpen(fileName);
            _active = m.FileName;
            return Task.FromResult(new ModelResult { Model = Summarize(m) });
        }
    }

    public Task<ModelResult> NewPartFromTemplateAsync(string name, string? template, CancellationToken ct)
        => NewFromTemplate(ModelKind.Part, name, template ?? options.DefaultTemplate);

    public Task<ModelResult> NewAssemblyFromTemplateAsync(string name, string? template, CancellationToken ct)
        => NewFromTemplate(ModelKind.Assembly, name, template ?? options.DefaultAssemblyTemplate);

    private Task<ModelResult> NewFromTemplate(ModelKind kind, string name, string template)
    {
        var n = CreoFiles.ValidateNewName(name, kind);
        CreoFiles.ValidateNewName(template, kind, "template");
        var file = n + CreoFiles.ExtensionOf(kind);
        lock (_lock)
        {
            if (CreoFiles.Exists(workFolder.Root, file) || Find(file) is not null)
            {
                throw new CreoException(ErrorCode.FileExists, $"{file} already exists.", "Choose another name.");
            }
            var m = Add(new FakeModel(file, kind, file) { IsModified = true });
            _active = m.FileName;
            return Task.FromResult(new ModelResult { Model = Summarize(m) });
        }
    }

    public Task<NewDrawingResult> NewDrawingFromTemplateAsync(string? model, string? name, string? template, string? views,
                                                              double? scale, string? frontView, CancellationToken ct)
    {
        var mode = CreoMcp.Core.Drawing.DrawingLayout.ParseViews(views);
        var t = CreoFiles.ValidateNewName(template ?? options.DefaultDrawingTemplate, ModelKind.Drawing, "template");
        lock (_lock)
        {
            var m = Resolve(model);
            if (m.Kind is not (ModelKind.Part or ModelKind.Assembly))
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"A drawing shows a part or an assembly; {m.FileName} is neither.",
                    "Pass model with the file name of an open .prt or .asm.");
            }
            var n = CreoFiles.ValidateNewName(name ?? System.IO.Path.GetFileNameWithoutExtension(m.FileName), ModelKind.Drawing);
            var file = n + ".drw";
            if (CreoFiles.Exists(workFolder.Root, file) || Find(file) is not null)
            {
                throw new CreoException(ErrorCode.FileExists, $"{file} already exists.", "Choose another name.");
            }
            // The fake plate is 60 x 8 x 40 mm on an A4 portrait sheet.
            var viewList = new List<DrawingViewInfo>();
            double? chosen = null;
            if (mode != CreoMcp.Core.Drawing.DrawingViews.None)
            {
                var plan = CreoMcp.Core.Drawing.DrawingLayout.Plan(210, 297, 60, 8, 40, mode, scale);
                chosen = plan.Scale;
                viewList.Add(new DrawingViewInfo { Name = "main_view", Role = "front", Center = plan.Front, Size = [60 * plan.Scale, 8 * plan.Scale], Scale = plan.Scale });
                if (plan.Side is not null) viewList.Add(new DrawingViewInfo { Name = "left_2", Role = "side", Center = plan.Side, Size = [40 * plan.Scale, 8 * plan.Scale], Scale = plan.Scale });
                if (plan.Below is not null) viewList.Add(new DrawingViewInfo { Name = "top_2", Role = "below", Center = plan.Below, Size = [60 * plan.Scale, 40 * plan.Scale], Scale = plan.Scale });
            }
            var d = Add(new FakeModel(file, ModelKind.Drawing, "") { IsModified = true, HasViews = viewList.Count > 0 });
            _active = d.FileName;
            return Task.FromResult(new NewDrawingResult
            {
                Model = Summarize(d), DrawingModel = m.FileName, Template = t + ".drw", Format = null,
                Sheet = new DrawingSheet { Width = 210, Height = 297, Unit = "mm", Orientation = "portrait" },
                Scale = chosen, ScaleText = chosen is double c ? CreoMcp.Core.Drawing.DrawingLayout.ScaleText(c) : null,
                Views = viewList,
                Undo = new UndoCall("close_model", new Dictionary<string, object?> { ["name"] = file, ["discard_changes"] = true }),
                Warnings = [$"The drawing is not saved yet. Check it with export_image, then save it with save_model (model: {file})."],
            });
        }
    }

    private int _nextNoteId = 700;

    private FakeModel FakeDrawing(string? model)
    {
        var d = Resolve(model);
        if (d.Kind != ModelKind.Drawing)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} is not a drawing.",
                "Pass model with the drawing's file name, e.g. bracket.drw, or make one with new_drawing_from_template.");
        }
        return d;
    }

    public Task<DrawingAnnotations> ListDrawingAnnotationsAsync(string? model, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            return Task.FromResult(new DrawingAnnotations
            {
                Model = d.FileName, DrawingModel = "plate.prt",
                TitleBlock =
                [
                    new TitleBlockField { Field = "DRAWING_NO", Source = "model", Value = "FAKE-001" },
                    new TitleBlockField { Field = "DESCRIPTION", Source = "missing" },
                    new TitleBlockField { Field = "scale", Source = "system" },
                ],
                Notes = d.Notes.Values.OrderBy(n => n.Id).ToList(), OtherNoteCount = 39, Dimensions = d.ShownDims.ToList(),
                Warnings = ["Missing title block fields show as &NAME on the sheet. They come from the parameters of plate.prt: set them there with set_parameter (create: true)."],
            });
        }
    }

    public Task<DrawingNoteResult> AddDrawingNoteAsync(string? model, string text, double[] position, CancellationToken ct)
    {
        var lines = CreoMcp.Core.Drawing.TitleBlockFields.NoteLines(text);
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var at = CreoMcp.Core.Drawing.TitleBlockFields.SheetPosition(position, 210, 297);
            var note = new DrawingNoteInfo { Id = _nextNoteId++, Text = string.Join("\n", lines), Position = at };
            d.Notes[note.Id] = note;
            d.IsModified = true;
            return Task.FromResult(new DrawingNoteResult
            {
                Model = d.FileName, Note = note,
                Undo = new UndoCall("remove_drawing_note", new Dictionary<string, object?> { ["model"] = d.FileName, ["note_id"] = note.Id }),
            });
        }
    }

    public Task<RemoveNoteResult> RemoveDrawingNoteAsync(string? model, IReadOnlyList<int> noteIds, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (noteIds.Count == 0 || noteIds.Any(id => !d.Notes.ContainsKey(id)))
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"Note {string.Join(", ", noteIds)} was not added by this server to {d.FileName}; nothing was removed.",
                    "Only notes from add_drawing_note and show_hole_notes can be removed (see list_drawing_annotations).");
            }
            foreach (var id in noteIds) d.Notes.Remove(id);
            return Task.FromResult(new RemoveNoteResult { Model = d.FileName, NoteIds = noteIds });
        }
    }

    public Task<MoveNoteResult> MoveDrawingNoteAsync(string? model, int noteId, double[] position, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (!d.Notes.TryGetValue(noteId, out var old)) throw new CreoException(ErrorCode.InvalidArgument, $"Note {noteId} of {d.FileName} was not added by this server, or it is gone.", "See list_drawing_annotations.");
            var note = old with { Position = CreoMcp.Core.Drawing.TitleBlockFields.SheetPosition(position, 210, 297) };
            d.Notes[noteId] = note;
            return Task.FromResult(new MoveNoteResult
            {
                Model = d.FileName, Note = note,
                Undo = new UndoCall("move_drawing_note", new Dictionary<string, object?> { ["model"] = d.FileName, ["note_id"] = noteId, ["position"] = old.Position }),
            });
        }
    }

    public Task<HolePositionsResult> AddHolePositionDimensionsAsync(string? model, string? view, string? fromX, string? fromY, CancellationToken ct)
    {
        var sides = CreoMcp.Core.Drawing.HolePositions.ParseSides(fromX, fromY);
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (view is not null) _ = PickViews(d, [view]);
            if (d.ShownDims.Any(x => x.Symbol == "ad1")) return Task.FromResult(new HolePositionsResult { Model = d.FileName, Added = [], Warnings = ["Nothing to add: the views already give the positions of these holes."] });
            var dim = new DrawingDimensionInfo { Symbol = "ad1", Value = 7, Type = "linear", View = view ?? "top_2", Position = [40, 100] };
            d.ShownDims.Add(dim);
            d.IsModified = true;
            return Task.FromResult(new HolePositionsResult
            {
                Model = d.FileName,
                Added = [new HolePositionInfo { Symbol = dim.Symbol, Value = dim.Value, View = dim.View, Direction = "horizontal", From = sides.X + " edge", To = "M6x12.0", Position = dim.Position }],
                Undo = new UndoCall("hide_drawing_dimensions", new Dictionary<string, object?> { ["model"] = d.FileName, ["dimensions"] = new[] { dim.Symbol } }),
            });
        }
    }

    public Task<BaseDimensionsResult> DimensionFromBaseAsync(string? model, string? view, string? fromX, string? fromY, IReadOnlyList<string>? keep, CancellationToken ct)
    {
        var (x, y) = CreoMcp.Core.Drawing.HolePositions.ParseSides(fromX, fromY);
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (view is not null) _ = PickViews(d, [view]);
            if (keep?.FirstOrDefault(k => d.ShownDims.All(s => s.Symbol != k)) is { } unknown)
                throw new CreoException(ErrorCode.InvalidArgument, $"keep: {unknown} is not shown in {d.FileName}; nothing was changed.", "Use list_drawing_annotations.");
            var sides = new[] { new BaseSide { View = "main_view", X = x, Y = y } };
            // The fake's first linear dimension plays the one from the opposite side.
            var old = d.ShownDims.FirstOrDefault(s => s.Type == "linear" && !s.Symbol.StartsWith("ad") && keep?.Contains(s.Symbol) != true);
            if (old is null || d.ShownDims.Any(s => s.Symbol == "ad2"))
                return Task.FromResult(new BaseDimensionsResult { Model = d.FileName, Base = sides, Added = [], Replaced = [], Warnings = ["Nothing to change: the shown dimensions already start at the base point."] });
            var dim = new DrawingDimensionInfo { Symbol = "ad2", Value = 40.5, Type = "linear", View = old.View, Position = old.Position };
            d.ShownDims.Remove(old);
            d.ShownDims.Add(dim);
            d.IsModified = true;
            return Task.FromResult(new BaseDimensionsResult
            {
                Model = d.FileName, Base = sides, Replaced = [old],
                Added = [new HolePositionInfo { Symbol = dim.Symbol, Value = dim.Value, View = dim.View, Direction = "horizontal", From = x + " edge", To = "edge", Position = dim.Position }],
                Undo = [
                    new UndoCall("hide_drawing_dimensions", new Dictionary<string, object?> { ["model"] = d.FileName, ["dimensions"] = new[] { dim.Symbol } }),
                    new UndoCall("show_model_dimensions", new Dictionary<string, object?> { ["model"] = d.FileName, ["view"] = old.View, ["dimensions"] = new[] { old.Symbol } }),
                ],
            });
        }
    }

    public Task<ChamferDimensionsResult> DimensionChamfersAsync(string? model, string? view, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var name = view is null ? "main_view" : PickViews(d, [view])[0];
            if (d.ShownDims.Any(s => s.Symbol == "ad3"))
                return Task.FromResult(new ChamferDimensionsResult { Model = d.FileName, Added = [], Replaced = [], Warnings = ["The 1 mm chamfer already has its dimension (ad3)."] });
            var dim = new DrawingDimensionInfo { Symbol = "ad3", Value = 1, Type = "linear", View = name, Position = [150, 220] };
            d.ShownDims.Add(dim);
            d.IsModified = true;
            return Task.FromResult(new ChamferDimensionsResult
            {
                Model = d.FileName, Replaced = [],
                Added = [new ChamferDimensionInfo { Symbol = dim.Symbol, Value = 1, Text = "1x45° (2x)", Count = 2, View = name, Position = dim.Position }],
                Undo = [new UndoCall("hide_drawing_dimensions", new Dictionary<string, object?> { ["model"] = d.FileName, ["dimensions"] = new[] { dim.Symbol } })],
            });
        }
    }

    public Task<AddViewResult> AddProjectedViewAsync(string? model, string side, string? parent, double gap, CancellationToken ct)
    {
        var where = CreoMcp.Core.Drawing.ProjectedView.ParseSide(side);
        lock (_lock)
        {
            var d = FakeDrawing(model);
            _ = PickViews(d, parent is null ? null : [parent]);
            var name = where switch { CreoMcp.Core.Drawing.ViewSide.Above => "bottom_2", CreoMcp.Core.Drawing.ViewSide.Below => "top_2", CreoMcp.Core.Drawing.ViewSide.Left => "right_2", _ => "left_2" };
            if (ViewsOf(d).Contains(name)) throw new CreoException(ErrorCode.InvalidArgument, $"The new view would lie on {name}; nothing was added.", "Use another side, or another gap.");
            ViewsOf(d).Add(name);
            d.IsModified = true;
            return Task.FromResult(new AddViewResult
            {
                Model = d.FileName, View = FakeView(d, name),
                Undo = new UndoCall("delete_drawing_views", new Dictionary<string, object?> { ["model"] = d.FileName, ["views"] = new[] { name } }),
            });
        }
    }

    public Task<ShowHoleNotesResult> ShowHoleNotesAsync(string? model, string? view, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var target = CreoMcp.Core.Names.NameMatch.Find(["main_view", "top_2", "left_2"], view ?? "top_2")
                ?? throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'; nothing was changed.", "Use one of: main_view, top_2, left_2.");
            if (d.Notes.Values.Any(n => n.Text == "M6x12.0"))
                return Task.FromResult(new ShowHoleNotesResult { Model = d.FileName, Shown = [], HoleDimensions = [], Warnings = ["1 of 1 hole note(s) were not added: a note that the drawing already shows is not shown twice."] });
            var note = new DrawingNoteInfo { Id = _nextNoteId++, Text = "M6x12.0", Position = [60, 180] };
            d.Notes[note.Id] = note;
            d.IsModified = true;
            return Task.FromResult(new ShowHoleNotesResult
            {
                Model = d.FileName, HoleDimensions = [],
                Shown = [new HoleNoteInfo { NoteId = note.Id, Text = note.Text, View = target, Position = note.Position }],
                Undo = new UndoCall("remove_drawing_note", new Dictionary<string, object?> { ["model"] = d.FileName, ["note_ids"] = new[] { note.Id } }),
            });
        }
    }

    public Task<ShowDimensionsResult> ShowModelDimensionsAsync(string? model, string? view, IReadOnlyList<string>? dimensions, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (!d.HasViews)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no views.", "Create the drawing with views: new_drawing_from_template with views standard.");
            }
            string[] views = ["top_2", "main_view", "left_2"];
            if (view is not null && CreoMcp.Core.Names.NameMatch.Find(views, view) is null)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'.", $"Use one of: {string.Join(", ", views)}; or omit view to use all views.");
            }
            (string Symbol, double Value, string Type, string View, double[] At)[] plate =
                [("d18", 8, "linear", "main_view", [46.6, 203.7]), ("d19", 40, "linear", "top_2", [54.1, 169.5]),
                 ("d20", 60, "linear", "top_2", [89.2, 173.4]), ("d22", 6.6, "diameter", "top_2", [53, 175.3])];
            foreach (var x in plate)
            {
                if (view is not null && !x.View.Equals(view, StringComparison.OrdinalIgnoreCase)) continue;
                if (dimensions is { Count: > 0 } && !dimensions.Contains(x.Symbol, StringComparer.OrdinalIgnoreCase)) continue;
                if (d.ShownDims.Any(s => s.Symbol == x.Symbol)) continue;
                d.ShownDims.Add(new DrawingDimensionInfo { Symbol = x.Symbol, Value = x.Value, Type = x.Type, View = x.View, Position = x.At });
            }
            d.IsModified = true;
            return Task.FromResult(new ShowDimensionsResult
            {
                Model = d.FileName, Shown = d.ShownDims.ToList(),
                Skipped = [new SkippedDimension { Symbol = "d10", Value = 0, Reason = "value 0 (a sketch or placement offset)" }],
                Warnings = ["Creo places the dimensions where the model's sketch had them. Look with export_image and move them with move_drawing_dimension."],
            });
        }
    }

    // Views deleted and display styles set, per drawing file.
    private readonly Dictionary<string, List<string>> _fakeViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Style, string Tangent)> _fakeDisplay = new(StringComparer.OrdinalIgnoreCase);

    private List<string> ViewsOf(FakeModel d)
    {
        if (!_fakeViews.TryGetValue(d.FileName, out var v)) _fakeViews[d.FileName] = v = d.HasViews ? ["main_view", "left_2", "top_2"] : [];
        return v;
    }

    private DrawingViewDetails FakeView(FakeModel d, string name)
    {
        var dims = d.ShownDims.Where(x => x.View == name).Select(x => x.Symbol).ToList();
        var (style, tangent) = _fakeDisplay.GetValueOrDefault(d.FileName + "/" + name, ("no_hidden", "dimmed"));
        var keep = CreoMcp.Core.Drawing.ViewRules.KeepReason(new(name, dims.Count, 0, false, false));
        return new DrawingViewDetails { Name = name, Sheet = 1, Scale = 1, Style = style, TangentEdges = tangent, Dimensions = dims, Empty = keep is null, KeepReason = keep };
    }

    private List<string> PickViews(FakeModel d, IReadOnlyList<string>? views)
    {
        var all = ViewsOf(d);
        if (views is not { Count: > 0 }) return all.ToList();
        return views.Select(v => CreoMcp.Core.Names.NameMatch.Find(all, v)
            ?? throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{v}'.", $"Use one of: {string.Join(", ", all)}.")).Distinct().ToList();
    }

    public Task<DrawingViewList> ListDrawingViewsAsync(string? model, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            return Task.FromResult(new DrawingViewList { Model = d.FileName, Views = ViewsOf(d).Select(v => FakeView(d, v)).ToList() });
        }
    }

    public Task<ViewDisplayResult> SetViewDisplayAsync(string? model, IReadOnlyList<string>? views, string? style, string? tangentEdges, CancellationToken ct)
    {
        var s = CreoMcp.Core.Drawing.ViewRules.ParseStyle(style);
        var t = CreoMcp.Core.Drawing.ViewRules.ParseTangent(tangentEdges);
        if (s is null && t is null) throw new CreoException(ErrorCode.InvalidArgument, "Neither style nor tangent_edges is given.", "Give style, e.g. hidden_line.");
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var done = new List<ViewDisplayChange>();
            foreach (var name in PickViews(d, views))
            {
                var old = FakeView(d, name);
                _fakeDisplay[d.FileName + "/" + name] = (s ?? old.Style!, t ?? old.TangentEdges!);
                done.Add(new ViewDisplayChange { View = name, Style = s ?? old.Style, TangentEdges = t ?? old.TangentEdges, PreviousStyle = old.Style, PreviousTangentEdges = old.TangentEdges });
            }
            d.IsModified = true;
            return Task.FromResult(new ViewDisplayResult
            {
                Model = d.FileName, Views = done,
                Undo = done.Select(x => (x.PreviousStyle, x.PreviousTangentEdges)).Distinct().Count() != 1 ? null
                    : new UndoCall("set_view_display", new Dictionary<string, object?>
                    {
                        ["model"] = d.FileName, ["views"] = done.Select(x => x.View).ToList(), ["style"] = done[0].PreviousStyle, ["tangent_edges"] = done[0].PreviousTangentEdges,
                    }),
            });
        }
    }

    public Task<DeleteViewsResult> DeleteDrawingViewsAsync(string? model, IReadOnlyList<string>? views, bool emptyOnly, CancellationToken ct)
    {
        if (emptyOnly == views is { Count: > 0 }) throw new CreoException(ErrorCode.InvalidArgument, "Give either views or empty_only: true.", "See list_drawing_views.");
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var all = ViewsOf(d).Select(v => FakeView(d, v)).ToList();
            if (emptyOnly && all.All(v => v.Empty)) throw new CreoException(ErrorCode.InvalidArgument, $"No view of {d.FileName} has dimensions or notes yet; nothing was deleted.", "Call show_model_dimensions first.");
            var picked = PickViews(d, views);
            var gone = all.Where(v => emptyOnly ? v.Empty : picked.Contains(v.Name)).ToList();
            foreach (var v in gone)
            {
                ViewsOf(d).Remove(v.Name);
                d.ShownDims.RemoveAll(x => x.View == v.Name);
            }
            d.IsModified = true;
            return Task.FromResult(new DeleteViewsResult
            {
                Model = d.FileName, Deleted = gone,
                Kept = all.Except(gone).Select(v => new KeptView { View = v.Name, Reason = v.KeepReason ?? "not named" }).ToList(),
            });
        }
    }

    public Task<ShowAxesResult> ShowModelAxesAsync(string? model, string? view, bool includeDatumAxes, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var views = new[] { "main_view", "top_2", "left_2" }.Where(v => string.IsNullOrEmpty(view) || v == view).ToList();
            if (views.Count == 0) throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} has no view '{view}'.", "Use one of: main_view, top_2, left_2.");
            d.IsModified = true;
            return Task.FromResult(new ShowAxesResult { Model = d.FileName, Views = views.Select(v => new ShowAxesView { View = v, Axes = ["A_2", "A_3"] }).ToList() });
        }
    }

    private readonly HashSet<int> _fakeCenterLines = [];

    public Task<CenterLinesResult> AddCenterLinesAsync(string? model, string? view, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (_fakeCenterLines.Count > 0)
                return Task.FromResult(new CenterLinesResult { Model = d.FileName, Created = [], Warnings = ["4 centerline(s) were already drawn; they were kept and not drawn twice."] });
            var created = new List<CenterLineInfo>();
            foreach (var (k, a, b) in new[] { ("cross", new[] { 64.7, 164.67 }, new[] { 70.3, 164.67 }), ("cross", new[] { 67.5, 161.87 }, new[] { 67.5, 167.47 }),
                         ("axis", new[] { 67.5, 196.67 }, new[] { 67.5, 210.67 }) })
            {
                var id = 900 + created.Count;
                _fakeCenterLines.Add(id);
                created.Add(new CenterLineInfo { Id = id, View = k == "axis" ? "main_view" : "top_2", Kind = k, From = a, To = b });
            }
            d.IsModified = true;
            return Task.FromResult(new CenterLinesResult
            {
                Model = d.FileName, Created = created,
                Undo = new UndoCall("remove_center_lines", new Dictionary<string, object?> { ["model"] = d.FileName, ["ids"] = created.Select(c => c.Id).ToList() }),
            });
        }
    }

    public Task<RemoveCenterLinesResult> RemoveCenterLinesAsync(string? model, IReadOnlyList<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0) throw new CreoException(ErrorCode.InvalidArgument, "ids is empty.", "Give the ids from add_center_lines.");
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var removed = ids.Where(_fakeCenterLines.Remove).ToList();
            return Task.FromResult(new RemoveCenterLinesResult { Model = d.FileName, Removed = removed, Missing = ids.Except(removed).ToList() });
        }
    }

    /// <summary>The fake never runs in test mode: vbapi_call is refused like on a default server.</summary>
    public Task<ApiCallResult> ApiCallAsync(string? model, string path, CreoMcp.Core.Generic.ApiArg? value, CancellationToken ct) =>
        throw new CreoException(ErrorCode.NotAllowed, "vbapi_call works only in test mode, and test mode is off.", "Use the curated tools.");

    public Task<ApiTypeInfo> DescribeApiAsync(string? type, string? search, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(search)) return Task.FromResult(new ApiTypeInfo { Kind = "search", Matches = ["IpfcModel.ListParams", "IpfcSheetOwner.GetSheetScale"] });
        if (!string.Equals(type, "IpfcModel", StringComparison.OrdinalIgnoreCase) && !string.Equals(type, "Model", StringComparison.OrdinalIgnoreCase))
            throw new CreoException(ErrorCode.InvalidArgument, $"The VB API has no type '{type}'.", "Search with vbapi_describe(search: ...).");
        return Task.FromResult(new ApiTypeInfo
        {
            Type = "IpfcModel", Kind = "interface",
            Members =
            [
                new ApiMemberInfo { Name = "FileName", Kind = "property", Type = "string", Settable = false, Access = "allowed" },
                new ApiMemberInfo { Name = "Save", Kind = "method", Type = "void", Parameters = [], Access = "blocked" },
            ],
        });
    }

    public Task<ApiGetResult> ApiGetAsync(string? model, string path, int offset, int limit, CancellationToken ct)
    {
        var parsed = CreoMcp.Core.Generic.ApiPath.Parse(path);
        lock (_lock)
        {
            if (parsed.Steps.Count == 1 && parsed.Steps[0].Name.Equals("FileName", StringComparison.OrdinalIgnoreCase) && parsed.Root == "model")
                return Task.FromResult(new ApiGetResult { Path = path, Type = "string", Value = model ?? "fake.prt" });
            if (parsed.Steps.Any(st => st.Name.Equals("Save", StringComparison.OrdinalIgnoreCase)))
                throw new CreoException(ErrorCode.NotAllowed, "vbapi_get does not call IpfcModel.Save not a read-only member.", "Use a curated tool for changes.");
            throw new CreoException(ErrorCode.NotSupportedByBackend, "The fake backend reads only model.FileName.", "Use the VB API backend.");
        }
    }

    public Task<HideDimensionsResult> HideDrawingDimensionsAsync(string? model, IReadOnlyList<string> dimensions, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var wanted = dimensions.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (wanted.Count == 0) throw new CreoException(ErrorCode.InvalidArgument, "dimensions is empty.", "Give the symbols to hide, e.g. [\"d22\"].");
            foreach (var w in wanted)
            {
                if (!d.ShownDims.Any(x => x.Symbol.Equals(w, StringComparison.OrdinalIgnoreCase)))
                    throw new CreoException(ErrorCode.InvalidArgument, $"Dimension '{w}' is not shown in {d.FileName}; nothing was hidden.", "See list_drawing_annotations.");
            }
            var hidden = d.ShownDims.Where(x => wanted.Contains(x.Symbol, StringComparer.OrdinalIgnoreCase)).ToList();
            d.ShownDims.RemoveAll(x => wanted.Contains(x.Symbol, StringComparer.OrdinalIgnoreCase));
            return Task.FromResult(new HideDimensionsResult
            {
                Model = d.FileName, Hidden = hidden,
                Undo = new UndoCall("show_model_dimensions", new Dictionary<string, object?> { ["model"] = d.FileName, ["dimensions"] = hidden.Select(h => h.Symbol).ToList() }),
            });
        }
    }

    public Task<MoveDimensionResult> MoveDrawingDimensionAsync(string? model, string dimension, double[] position, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var at = CreoMcp.Core.Drawing.TitleBlockFields.SheetPosition(position, 210, 297);
            var i = d.ShownDims.FindIndex(x => x.Symbol.Equals(dimension?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (i < 0)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"Dimension '{dimension}' is not shown in {d.FileName}.",
                    d.ShownDims.Count == 0 ? "Show the model's dimensions first with show_model_dimensions." : $"Shown dimensions: {string.Join(", ", d.ShownDims.Select(x => x.Symbol))}.");
            }
            var before = d.ShownDims[i];
            d.ShownDims[i] = before with { Position = at };
            return Task.FromResult(new MoveDimensionResult
            {
                Model = d.FileName, Dimension = d.ShownDims[i],
                Undo = new UndoCall("move_drawing_dimension", new Dictionary<string, object?> { ["model"] = d.FileName, ["dimension"] = before.Symbol, ["position"] = before.Position }),
            });
        }
    }

    public Task<ArrangeDimensionsResult> MoveDrawingDimensionsAsync(string? model, IReadOnlyList<DimensionPositionInput> moves, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (moves is null || moves.Count == 0) throw new CreoException(ErrorCode.InvalidArgument, "moves is empty.", "Give a list of {dimension, position}.");
            foreach (var m in moves)
            {
                CreoMcp.Core.Drawing.TitleBlockFields.SheetPosition(m.Position, 210, 297, $"position of {m.Dimension}");
                if (!d.ShownDims.Any(x => x.Symbol.Equals(m.Dimension, StringComparison.OrdinalIgnoreCase)))
                    throw new CreoException(ErrorCode.InvalidArgument, $"Dimension '{m.Dimension}' is not shown in {d.FileName}; nothing was moved.", "Use symbols from show_model_dimensions.");
            }
            var moved = new List<ArrangedDimension>();
            foreach (var m in moves)
            {
                var i = d.ShownDims.FindIndex(x => x.Symbol.Equals(m.Dimension, StringComparison.OrdinalIgnoreCase));
                moved.Add(new ArrangedDimension { Symbol = d.ShownDims[i].Symbol, From = d.ShownDims[i].Position, To = m.Position });
                d.ShownDims[i] = d.ShownDims[i] with { Position = m.Position };
            }
            return Task.FromResult(new ArrangeDimensionsResult { Model = d.FileName, Moved = moved, Left = [], Undo = FakeUndoMoves(d, moved) });
        }
    }

    public Task<ArrangeDimensionsResult> ArrangeDrawingDimensionsAsync(string? model, string? view, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (d.ShownDims.Count == 0) throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no model dimensions.", "Show them first with show_model_dimensions.");
            // Fake layout: horizontal-looking dims above y 190, others left of x 40, one row apart.
            var moved = new List<ArrangedDimension>();
            for (var i = 0; i < d.ShownDims.Count; i++)
            {
                var x = d.ShownDims[i];
                if (view is not null && !string.Equals(x.View, view, StringComparison.OrdinalIgnoreCase)) continue;
                double[] to = x.Type == "diameter" ? [45, 190] : [60 + 7 * i, 190];
                moved.Add(new ArrangedDimension { Symbol = x.Symbol, From = x.Position, To = to, Placement = "fake" });
                d.ShownDims[i] = x with { Position = to };
            }
            return Task.FromResult(new ArrangeDimensionsResult
            {
                Model = d.FileName, Moved = moved, Left = [], Undo = FakeUndoMoves(d, moved),
                Warnings = ["This is a first layout from rules. Look at it with export_image."],
            });
        }
    }

    public async Task<ArrangeDimensionsResult> CleanupDrawingDimensionsAsync(string? model, string? view, double? offset, double? increment, bool arrangeFirst, CancellationToken ct)
    {
        CreoMcp.Core.Drawing.DimensionCleanup.Distance(offset, CreoMcp.Core.Drawing.DimensionCleanup.DefaultOffset, "offset");
        var step = CreoMcp.Core.Drawing.DimensionCleanup.Distance(increment, CreoMcp.Core.Drawing.DimensionCleanup.DefaultIncrement, "increment");
        List<DrawingDimensionInfo> before;
        lock (_lock) before = [.. FakeDrawing(model).ShownDims];
        if (arrangeFirst) await ArrangeDrawingDimensionsAsync(model, view, ct);
        lock (_lock)
        {
            var d = FakeDrawing(model);
            if (d.ShownDims.Count == 0) throw new CreoException(ErrorCode.InvalidArgument, $"{d.FileName} shows no model dimensions.", "Show them first with show_model_dimensions.");
            // Fake cleanup: every linear dimension one increment higher.
            for (var i = 0; i < d.ShownDims.Count; i++)
            {
                var x = d.ShownDims[i];
                if (x.Type != "linear" || x.Position is null || (view is not null && !string.Equals(x.View, view, StringComparison.OrdinalIgnoreCase))) continue;
                d.ShownDims[i] = x with { Position = [x.Position[0], x.Position[1] + step] };
            }
            var moved = CreoMcp.Core.Drawing.DimensionCleanup.Moved(before, d.ShownDims);
            return new ArrangeDimensionsResult { Model = d.FileName, Moved = moved, Left = [], Undo = FakeUndoMoves(d, moved) };
        }
    }

    public Task<CenterViewsResult> CenterDrawingViewsAsync(string? model, double[]? offset, CancellationToken ct)
    {
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var given = CreoMcp.Core.Drawing.ViewCentering.Offset(offset, 210, 297);
            // Fake centering: the views belong 10 mm further left and 25 mm higher, once.
            var shift = given ?? (d.ViewsCentered ? new CreoMcp.Core.Drawing.Point2(0, 0) : new CreoMcp.Core.Drawing.Point2(-10, 25));
            d.ViewsCentered = given is null;
            var moves = shift.X != 0 || shift.Y != 0;
            if (moves)
            {
                for (var i = 0; i < d.ShownDims.Count; i++)
                    if (d.ShownDims[i].Position is { } p) d.ShownDims[i] = d.ShownDims[i] with { Position = [p[0] + shift.X, p[1] + shift.Y] };
                d.IsModified = true;
            }
            return Task.FromResult(new CenterViewsResult
            {
                Model = d.FileName, Shift = [shift.X, shift.Y], Notes = [], Block = [30, 90, 180, 280], FreeArea = given is null ? [5, 80, 205, 292] : null,
                Views = moves ? [.. ViewsOf(d).Select(v => new MovedView { View = v, From = [100, 150], To = [100 + shift.X, 150 + shift.Y] })] : [],
                Undo = moves ? new UndoCall("center_drawing_views", new Dictionary<string, object?> { ["model"] = d.FileName, ["offset"] = new[] { -shift.X, -shift.Y } }) : null,
            });
        }
    }

    private static UndoCall FakeUndoMoves(FakeModel d, List<ArrangedDimension> moved) =>
        new("move_drawing_dimensions", new Dictionary<string, object?>
        {
            ["model"] = d.FileName,
            ["moves"] = moved.Select(m => (object)new Dictionary<string, object?> { ["dimension"] = m.Symbol, ["position"] = m.From }).ToList(),
        });

    public Task<CloseResult> CloseModelAsync(string fileName, bool discardChanges, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Find(fileName) ?? throw NotOpen(fileName);
            if (m.IsModified && !discardChanges)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{m.FileName} has unsaved changes.",
                    "Call save_model first, or call close_model with discard_changes: true to lose the changes.");
            }
            _models.Remove(m);
            if (_active == m.FileName) _active = null;
            return Task.FromResult(new CloseResult { FileName = m.FileName, DiscardedChanges = m.IsModified });
        }
    }

    // ---- structure: every fake part is the same 100 x 50 x 10 mm plate made by EXTRUDE_1.

    private static readonly FeatureInfo[] PlateFeatures =
    [
        new() { Id = 1, Name = "RIGHT", Number = 1, Type = "DATUM_PLANE", Status = "active", Visible = true },
        new() { Id = 3, Name = "TOP", Number = 2, Type = "DATUM_PLANE", Status = "active", Visible = true },
        new() { Id = 5, Name = "FRONT", Number = 3, Type = "DATUM_PLANE", Status = "active", Visible = true },
        new() { Id = 7, Name = "PRT_CSYS_DEF", Number = 4, Type = "COORD_SYS", Status = "active", Visible = true, Parents = [1, 3, 5] },
        new() { Id = 40, Name = "EXTRUDE_1", Number = 5, Type = "PROTRUSION", Subtype = "Extrude", Status = "active", Visible = true, Parents = [3, 5] },
    ];

    private static readonly DimensionInfo[] PlateDimensions =
    [
        new() { Id = 0, Symbol = "d0", Value = 100, Type = "linear", FeatureId = 40, FeatureName = "EXTRUDE_1", RelationDriven = false },
        new() { Id = 1, Symbol = "d1", Value = 50, Type = "linear", FeatureId = 40, FeatureName = "EXTRUDE_1", RelationDriven = false },
        new() { Id = 2, Symbol = "d2", Value = 10, Type = "linear", FeatureId = 40, FeatureName = "EXTRUDE_1", RelationDriven = false },
    ];

    public Task<FeatureList> ListFeaturesAsync(string? model, bool includeHidden, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Solid(model, "list_features");
            return Task.FromResult(new FeatureList { Model = m.FileName, Features = FeatureList.WithChildren(PlateFeatures) });
        }
    }

    public Task<ReferenceList> ListReferencesAsync(string? model, int maxSurfaces, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Solid(model, "list_references");
            SurfaceRef Face(int id, double area, double[] center, double[] normal) => new()
            {
                Ref = $"geom:surface:{id}", Id = id, FeatureId = 40, FeatureName = "EXTRUDE_1", Kind = "plane",
                Area = area, Center = center, Normal = normal,
            };
            var faces = new List<SurfaceRef>
            {
                Face(41, 5000, [0, 10, 0], [0, 1, 0]), Face(42, 5000, [0, 0, 0], [0, -1, 0]),
                Face(43, 1000, [0, 5, 25], [0, 0, 1]), Face(44, 1000, [0, 5, -25], [0, 0, -1]),
                Face(45, 500, [50, 5, 0], [1, 0, 0]), Face(46, 500, [-50, 5, 0], [-1, 0, 0]),
            };
            return Task.FromResult(new ReferenceList
            {
                Model = m.FileName,
                LengthUnit = "mm",
                DatumPlanes =
                [
                    new() { Ref = "datum:RIGHT", Name = "RIGHT", Id = 2, FeatureId = 1, Origin = [0, 0, 0], Normal = [1, 0, 0] },
                    new() { Ref = "datum:TOP", Name = "TOP", Id = 4, FeatureId = 3, Origin = [0, 0, 0], Normal = [0, 1, 0] },
                    new() { Ref = "datum:FRONT", Name = "FRONT", Id = 6, FeatureId = 5, Origin = [0, 0, 0], Normal = [0, 0, 1] },
                ],
                Axes = [],
                CoordinateSystems =
                [
                    new() { Ref = "csys:PRT_CSYS_DEF", Name = "PRT_CSYS_DEF", Id = 8, FeatureId = 7, Origin = [0, 0, 0], XAxis = [1, 0, 0], YAxis = [0, 1, 0], ZAxis = [0, 0, 1] },
                ],
                Points = [],
                Surfaces = faces.Take(Math.Clamp(maxSurfaces, 0, 500)).ToList(),
                SurfaceCount = faces.Count,
            });
        }
    }

    public Task<ParameterList> GetParametersAsync(string? model, int? featureId, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(model);
            if (featureId.HasValue)
            {
                RequireFeature(Solid(model, "get_parameters with feature_id"), featureId.Value);
                return Task.FromResult(new ParameterList { Model = m.FileName, FeatureId = featureId, Parameters = [] });
            }
            return Task.FromResult(new ParameterList
            {
                Model = m.FileName,
                Parameters = m.Params.Select(p => new ParameterInfo
                {
                    Name = p.Key, Type = TypeName(p.Value), Value = p.Value, RelationDriven = false, Designated = true,
                }).ToList(),
            });
        }
    }

    private static string TypeName(object v) => v switch { string => "string", double => "real", int => "integer", bool => "boolean", _ => "not_set" };

    public Task<DimensionList> ListDimensionsAsync(string? model, int? featureId, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Solid(model, "list_dimensions");
            if (featureId.HasValue) RequireFeature(m, featureId.Value);
            var dims = PlateDimensions.Where(d => featureId is null || d.FeatureId == featureId).Select(d => d with { Value = m.Dims[d.Symbol] }).ToList();
            return Task.FromResult(new DimensionList { Model = m.FileName, FeatureId = featureId, LengthUnit = "mm", Dimensions = dims });
        }
    }

    public Task<ModelInfo> GetModelInfoAsync(string? model, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(model);
            if (m.Kind == ModelKind.Drawing) return Task.FromResult(new ModelInfo { Model = Summarize(m) });
            return Task.FromResult(new ModelInfo
            {
                Model = Summarize(m),
                Units = new() { System = "millimeter Kilogram Sec (mmKs)", Length = "mm", Mass = "kg" },
                MassProperties = new() { Volume = 50000, SurfaceArea = 13000, Density = 1, Mass = 50000, CenterOfGravity = [0, 5, 0], MassIsReal = false },
                BoundingBox = new() { Min = [-50, 0, -25], Max = [50, 10, 25], Size = [100, 10, 50] },
                FeatureCount = PlateFeatures.Length,
                SuppressedFeatureCount = 0,
                FailedFeatureCount = 0,
                Warnings = ["No material is assigned: mass equals volume (density 1.0). Do not report it as a real mass."],
            });
        }
    }

    /// <summary>The same plate as model_info: 100 x 10 x 50 without holes.</summary>
    public Task<Core.DrawingLibrary.RawPart> GetPartFactsAsync(string? model, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(model);
            if (m.Kind == ModelKind.Assembly)
                throw new CreoException(ErrorCode.NotSupportedByBackend, $"{m.FileName} is not a part.", "The library has drawings of single parts only. Work without examples.");
            return Task.FromResult(new Core.DrawingLibrary.RawPart
            {
                FileName = Path.ChangeExtension(m.FileName, ".prt"), BoxMin = [-50, 0, -25], BoxMax = [50, 10, 25], Volume = 50000,
                FeatureTypes = PlateFeatures.GroupBy(f => f.Type).ToDictionary(g => g.Key, g => g.Count()),
            });
        }
    }

    // ---- M4. A model whose name contains "broken" fails regeneration at EXTRUDE_1 (id 40).

    public Task<RegenResult> RegenerateAsync(string? model, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Solid(model, "regenerate");
            if (m.FileName.Contains("broken", StringComparison.OrdinalIgnoreCase))
            {
                throw new CreoException(ErrorCode.RegenFailed,
                    $"Regeneration of {m.FileName} failed: EXTRUDE_1 (id 40, PROTRUSION) failed.",
                    "Check the dimensions of EXTRUDE_1 with list_dimensions; undo the last change or set a valid value, then regenerate again.",
                    featureId: 40);
            }
            return Task.FromResult(new RegenResult { Model = m.FileName, Regenerated = true, FeatureCount = PlateFeatures.Length, DurationMs = 1 });
        }
    }

    public Task<ExportResult> ExportStepAsync(string? model, string? path, bool overwrite, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Solid(model, "export_step");
            var fullPath = OutputFiles.Prepare(workFolder, path, Path.GetFileNameWithoutExtension(m.FileName) + ".stp", StepExtensions, overwrite);
            var existed = File.Exists(fullPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, $"ISO-10303-21;\nHEADER;\n/* fake STEP of {m.FileName} */\nENDSEC;\nEND-ISO-10303-21;\n");
            return Task.FromResult(new ExportResult
            {
                Model = m.FileName, Format = "STEP", Path = workFolder.ToRelative(fullPath),
                Bytes = new FileInfo(fullPath).Length, Overwritten = existed,
            });
        }
    }

    public Task<ExportResult> ExportDrawingAsync(string? model, string format, string? path, bool overwrite, CancellationToken ct)
    {
        var kind = DrawingExportFormat.Parse(format);
        lock (_lock)
        {
            var d = FakeDrawing(model);
            var ext = DrawingExportFormat.Extensions(kind);
            var fullPath = OutputFiles.Prepare(workFolder, path, Path.GetFileNameWithoutExtension(d.FileName) + ext[0], ext, overwrite);
            var existed = File.Exists(fullPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, kind == "PDF" ? "%PDF-1.4\n% fake drawing\n%%EOF\n" : "0\nSECTION\n0\nEOF\n");
            return Task.FromResult(new ExportResult
            {
                Model = d.FileName, Format = kind, Path = workFolder.ToRelative(fullPath),
                Bytes = new FileInfo(fullPath).Length, Overwritten = existed, Sheets = 1,
            });
        }
    }

    public Task<ImageResult> ExportImageAsync(string? model, string? view, int width, int height, string? path, bool overwrite, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(model);
            var savePath = path is null ? null : OutputFiles.Prepare(workFolder, path, Path.GetFileNameWithoutExtension(m.FileName) + ".png", [".png"], overwrite);
            string[] views = ["FRONT", "TOP", "RIGHT"];
            if (view is not null && !views.Contains(view, StringComparer.OrdinalIgnoreCase))
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{m.FileName} has no saved view '{view}'.",
                    $"Use one of: {string.Join(", ", views)}, or leave view empty for the current orientation.");
            }
            if (savePath is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
                File.WriteAllBytes(savePath, OnePixelPng);
            }
            return Task.FromResult(new ImageResult
            {
                Model = m.FileName, View = view?.ToUpperInvariant() ?? "current", Width = width, Height = height,
                Path = savePath is null ? null : workFolder.ToRelative(savePath), AvailableViews = views,
                Warnings = ["Fake backend: the image is a 1x1 placeholder."], Png = OnePixelPng,
            });
        }
    }

    // ---- M5. d2 (plate thickness) <= 0 fails regeneration and is undone. Feature operations are refused like the
    // VB API backend does in Creo's default No-Resolve mode.

    public Task<ChangeResult> SetDimensionAsync(string? model, int? featureId, string dimension, double value, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Solid(model, "set_dimension");
            if (featureId.HasValue) RequireFeature(m, featureId.Value);
            var dim = PlateDimensions.FirstOrDefault(d => d.Symbol.Equals(dimension, StringComparison.OrdinalIgnoreCase) || d.Id.ToString() == dimension)
                ?? throw new CreoException(ErrorCode.ReferenceNotFound, $"No dimension {dimension} in {m.FileName}.", "Use list_dimensions to get dimension symbols such as d12.");
            if (featureId.HasValue && dim.FeatureId != featureId)
            {
                throw new CreoException(ErrorCode.ReferenceNotFound, $"Dimension {dim.Symbol} does not belong to feature {featureId}.", "Use list_dimensions with feature_id.");
            }
            var old = m.Dims[dim.Symbol];
            if (dim.Symbol == "d2" && value <= 0)
            {
                throw new CreoException(ErrorCode.RegenFailed,
                    $"Regeneration of {m.FileName} failed at EXTRUDE_1 (id 40, PROTRUSION, failed). The change was undone: {dim.Symbol} is {old} again.",
                    "Choose a value that keeps the feature valid.", featureId: 40);
            }
            m.Dims[dim.Symbol] = value;
            m.IsModified = true;
            return Task.FromResult(new ChangeResult
            {
                Model = m.FileName, Change = $"{dim.Symbol} of EXTRUDE_1 (id 40): {old} -> {value}", OldValue = old, NewValue = value,
                Regen = FakeRegen(m),
                Undo = new UndoCall("set_dimension", new Dictionary<string, object?> { ["model"] = m.FileName, ["dimension"] = dim.Symbol, ["value"] = old }),
            });
        }
    }

    public Task<ChangeResult> SetParameterAsync(string? model, int? featureId, string name, ParameterInput value, bool create, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(model);
            if (featureId.HasValue) RequireFeature(Solid(model, "set_parameter with feature_id"), featureId.Value);
            object? old = m.Params.TryGetValue(name, out var o) ? o : null;
            if (old is null && !create)
            {
                throw new CreoException(ErrorCode.ReferenceNotFound, $"No parameter {name} in {m.FileName}.",
                    "Use get_parameters to see the parameters, or pass create: true to add it.");
            }
            var converted = value.ConvertTo(old is null ? value.NewParameterType : TypeName(old), name);
            m.Params[name] = converted;
            m.IsModified = true;
            return Task.FromResult(new ChangeResult
            {
                Model = m.FileName, Change = old is null ? $"created {name} = {converted}" : $"{name}: {old} -> {converted}",
                OldValue = old, NewValue = converted, Regen = m.Kind == ModelKind.Drawing ? null : FakeRegen(m),
                Undo = old is null ? null : new UndoCall("set_parameter", new Dictionary<string, object?> { ["model"] = m.FileName, ["name"] = name, ["value"] = old }),
            });
        }
    }

    public Task<ChangeResult> SuppressFeatureAsync(string? model, int featureId, CancellationToken ct) => FeatureOp(model, featureId, "suppress_feature");

    public Task<ChangeResult> ResumeFeatureAsync(string? model, int featureId, CancellationToken ct) => FeatureOp(model, featureId, "resume_feature");

    public Task<ChangeResult> DeleteFeatureAsync(string? model, int featureId, CancellationToken ct) => FeatureOp(model, featureId, "delete_feature");

    private Task<ChangeResult> FeatureOp(string? model, int featureId, string tool)
    {
        lock (_lock)
        {
            var m = Solid(model, tool);
            RequireFeature(m, featureId);
            throw new CreoException(KnownErrors.FeatureOpsNeedResolveMode(tool));
        }
    }

    public Task<SaveResult> SaveModelAsync(string? model, string? name, bool overwrite, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(model);
            var dir = Path.GetDirectoryName(workFolder.Resolve(m.Path))!;
            if (workFolder.ToRelative(dir).StartsWith("templates", StringComparison.OrdinalIgnoreCase))
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"{m.FileName} is in the templates folder and is not saved.", "Save it under a new name in another folder.");
            }
            string? renamedFrom = null;
            var ext = Path.GetExtension(m.FileName);
            if (name is not null)
            {
                var newName = CreoFiles.ValidateNewName(name, m.Kind) + ext;
                if (!newName.Equals(m.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (Find(newName) is not null)
                    {
                        throw new CreoException(ErrorCode.InvalidArgument, $"A model {newName} is already open in Creo.", "Choose another name.");
                    }
                    if (CreoFiles.Exists(dir, newName) && !overwrite)
                    {
                        throw new CreoException(ErrorCode.FileExists, $"{newName} already exists in {workFolder.ToRelative(dir)}.",
                            "Choose another name, or pass overwrite: true if the user agreed (Creo then writes a new version of that file).");
                    }
                    renamedFrom = m.FileName;
                    if (_active == m.FileName) _active = newName;
                    m.FileName = newName;
                    m.Path = workFolder.ToRelative(Path.Combine(dir, newName));
                }
            }
            var latest = CreoFiles.FindLatest(dir, m.FileName);
            var version = latest is null ? 1 : int.TryParse(Path.GetExtension(latest).TrimStart('.'), out var v) ? v + 1 : 2;
            var file = Path.Combine(dir, $"{m.FileName}.{version}");
            File.WriteAllText(file, "");
            m.IsModified = false;
            return Task.FromResult(new SaveResult { Model = m.FileName, Path = workFolder.ToRelative(file), RenamedFrom = renamedFrom });
        }
    }

    // ---- fallback creation: same argument checks as the VB API backend, no geometry.

    private UdfLibrary Udfs() => new(Path.Combine(workFolder.Root, UdfLibrary.FolderName));

    public Task<UdfList> ListUdfsAsync(CancellationToken ct)
    {
        var (udfs, warnings) = Udfs().List();
        return Task.FromResult(new UdfList { Folder = UdfLibrary.FolderName, Udfs = udfs, Warnings = warnings.Count == 0 ? null : warnings });
    }

    public Task<PlaceUdfResult> PlaceUdfAsync(string? model, PlaceUdfInput input, CancellationToken ct)
    {
        var plan = Udfs().Plan(input);
        lock (_lock)
        {
            var m = Solid(model, "place_udf");
            foreach (var r in plan.References) ReferenceString.Parse(r.Reference, $"references[\"{r.Prompt}\"]");
            var group = m.NextFeatureId;
            m.NextFeatureId += 2;
            m.IsModified = true;
            var feats = new List<FeatureInfo>
            {
                new() { Id = group, Name = plan.Udf.Name.ToUpperInvariant(), Type = "GROUP_HEAD", Status = "active", Visible = true },
                new() { Id = group + 1, Type = "HOLE", Status = "active", Visible = true, Parents = [group] },
            };
            var dims = new List<DimensionInfo>
            {
                new() { Id = 100 + group, Symbol = $"d{100 + group}", Value = 1, Type = "diameter", FeatureId = group + 1, RelationDriven = false },
            };
            return Task.FromResult(new PlaceUdfResult
            {
                Model = m.FileName, Udf = plan.Udf.Name, GroupId = group, Features = feats, Dimensions = dims,
                Regen = FakeRegen(m) with { FeatureCount = PlateFeatures.Length + (m.NextFeatureId - 900) },
                Undo = new UndoCall("delete_feature", new Dictionary<string, object?> { ["model"] = m.FileName, ["feature_id"] = group }),
            });
        }
    }

    public Task<AssembleResult> AssembleComponentAsync(string? assembly, string component, IReadOnlyList<ConstraintInput> constraints, CancellationToken ct)
    {
        var types = ConstraintTypes.Check(constraints);
        var full = workFolder.Resolve(component, "component");
        var file = CreoFiles.StripVersion(Path.GetFileName(full)).ToLowerInvariant();
        if (CreoFiles.KindOf(file) is not (ModelKind.Part or ModelKind.Assembly))
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"component '{component}' is not a part or assembly file.", "Give a .prt or .asm path relative to the work folder.");
        }
        if (!CreoFiles.Exists(Path.GetDirectoryName(full)!, file))
        {
            throw new CreoException(ErrorCode.ModelNotFound, $"No file {file} in {workFolder.ToRelative(Path.GetDirectoryName(full)!)}.", "Give a path relative to the work folder.");
        }
        lock (_lock)
        {
            var m = Resolve(assembly);
            if (m.Kind != ModelKind.Assembly)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"assemble_component needs an assembly; {m.FileName} is not one.",
                    "Pass assembly with the file name of an open .asm, or create one with new_assembly_from_template.");
            }
            foreach (var c in constraints)
            {
                if (c.AssemblyRef is not null) ReferenceString.Parse(c.AssemblyRef, "assembly_ref");
                if (c.ComponentRef is not null) ReferenceString.Parse(c.ComponentRef, "component_ref");
            }
            var id = m.NextFeatureId++;
            m.Components.Add((id, file, types.Count == 1 && types[0].Name == "default"));
            m.IsModified = true;
            var fully = types.Any(t => t.Name is "default" or "fix" or "csys") || types.Count >= 3;
            return Task.FromResult(new AssembleResult
            {
                Assembly = m.FileName, Component = file, ComponentId = id, ConstraintCount = types.Count, FullyConstrained = fully,
                Origin = [0, 0, 0], Regen = FakeRegen(m),
                Undo = new UndoCall("delete_feature", new Dictionary<string, object?> { ["model"] = m.FileName, ["feature_id"] = id }),
                Warnings = fully ? null : ["The component is not fully constrained: it can still move. Add constraints until fully_constrained is true."],
            });
        }
    }

    public Task<InterferenceResult> InterferenceCheckAsync(string? assembly, CancellationToken ct)
    {
        lock (_lock)
        {
            var m = Resolve(assembly);
            if (m.Kind != ModelKind.Assembly)
            {
                throw new CreoException(ErrorCode.InvalidArgument, $"interference_check works on assemblies only; {m.FileName} is not one.", "Pass assembly with the file name of an open .asm.");
            }
            // Fake rule: components placed with "default" sit on top of each other.
            var atOrigin = m.Components.Where(c => c.AtOrigin).ToList();
            var pairs = new List<InterferencePair>();
            for (var i = 0; i < atOrigin.Count; i++)
                for (var j = i + 1; j < atOrigin.Count; j++)
                    pairs.Add(new InterferencePair
                    {
                        First = new ComponentRef { Model = atOrigin[i].File, Path = [atOrigin[i].Id] },
                        Second = new ComponentRef { Model = atOrigin[j].File, Path = [atOrigin[j].Id] },
                        Volume = 1000,
                    });
            return Task.FromResult(new InterferenceResult
            {
                Assembly = m.FileName, Interferes = pairs.Count > 0, Pairs = pairs, TotalVolume = pairs.Sum(p => p.Volume ?? 0), LengthUnit = "mm",
            });
        }
    }

    public Task<MapkeyResult> RunMapkeyAsync(string name, CancellationToken ct)
    {
        var mk = MapkeyFile.Find(workFolder.Root, name);
        lock (_lock)
        {
            return Task.FromResult(new MapkeyResult
            {
                Name = mk.Name, Label = mk.Label, ActiveModel = _active,
                Warnings = ["Creo reports no result for macros. Check what happened with list_features, model_info or export_image."],
            });
        }
    }

    private static RegenResult FakeRegen(FakeModel m) =>
        new() { Model = m.FileName, Regenerated = true, FeatureCount = PlateFeatures.Length, DurationMs = 1 };

    private static readonly string[] StepExtensions = [".stp", ".step"];

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    private FakeModel Resolve(string? model)
    {
        if (!string.IsNullOrWhiteSpace(model)) return Find(model) ?? throw NotOpen(model);
        return (_active is null ? null : Find(_active))
            ?? throw new CreoException(ErrorCode.NoActiveModel, "No model is active in Creo.",
                "Open a model with open_model, or pass model with the file name of an open model (see list_open_models).");
    }

    private FakeModel Solid(string? model, string tool)
    {
        var m = Resolve(model);
        if (m.Kind == ModelKind.Drawing)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{tool} works on parts and assemblies; {m.FileName} is not one.",
                "Pass model with the file name of a part (.prt) or assembly (.asm).");
        }
        return m;
    }

    private static void RequireFeature(FakeModel m, int id)
    {
        if (PlateFeatures.All(f => f.Id != id))
        {
            throw new CreoException(ErrorCode.ReferenceNotFound, $"No feature with id {id} in {m.FileName}.", "Use list_features to get feature IDs.");
        }
    }

    public void Dispose() { }

    private FakeModel? Find(string fileName) =>
        _models.FirstOrDefault(m => m.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                                    Path.GetFileNameWithoutExtension(m.FileName).Equals(fileName, StringComparison.OrdinalIgnoreCase));

    private FakeModel Add(FakeModel m)
    {
        _models.Add(m);
        return m;
    }

    private static CreoException NotOpen(string fileName) =>
        new(ErrorCode.ModelNotFound, $"No model {fileName} is open in Creo.", "Use list_open_models or open_model.");

    private ModelSummary Summarize(FakeModel m) => new()
    {
        FileName = m.FileName,
        Name = Path.GetFileNameWithoutExtension(m.FileName).ToUpperInvariant(),
        Type = m.Kind,
        Path = m.Path,
        InWorkFolder = true,
        IsModified = m.IsModified,
        Displayed = true,
        Active = m.FileName == _active,
        Units = m.Kind == ModelKind.Drawing ? null : "millimeter Kilogram Sec (mmKs)",
    };

    private sealed record FakeModel(string FileName, ModelKind Kind, string Path)
    {
        public string FileName { get; set; } = FileName;
        public string Path { get; set; } = Path;
        public bool IsModified { get; set; }
        public Dictionary<string, double> Dims { get; } = PlateDimensions.ToDictionary(d => d.Symbol, d => d.Value, StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, object> Params { get; } = new(StringComparer.OrdinalIgnoreCase) { ["DESCRIPTION"] = "Fake plate", ["MODELED_BY"] = "" };
        public int NextFeatureId { get; set; } = 900;
        public List<(int Id, string File, bool AtOrigin)> Components { get; } = [];
        public bool HasViews { get; set; }
        public Dictionary<int, DrawingNoteInfo> Notes { get; } = [];
        public List<DrawingDimensionInfo> ShownDims { get; } = [];
        public bool ViewsCentered { get; set; }
    }
}
