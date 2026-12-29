namespace ImageOrganizer.Core;

/// <summary>A camera in the database, as the lists show it; all null for files without one.</summary>
public sealed record CameraInfo(string? Camera, string? Make, string? Model);

/// <summary>What is chosen for camera, make and model, each a <see cref="ChoiceList"/> of names; null or empty when it doesn't matter.</summary>
public sealed record CameraSelection(string? Camera = null, string? Make = null, string? Model = null);

/// <summary>The three ways to choose a camera.</summary>
public enum CameraPart { Camera, Make, Model }

/// <summary>
/// Lets camera, make and model follow each other: each offers only what goes with the other two, and a new choice in
/// one takes out what no longer fits from the others. With the make Apple, only Apple's cameras and models are left.
/// </summary>
public sealed class CameraChoices(IReadOnlyList<CameraInfo> cameras)
{
    private static readonly CameraPart[] Parts = [CameraPart.Camera, CameraPart.Make, CameraPart.Model];

    /// <summary>The values to offer for a part, in alphabetical order, with "(none)" last when there are files without one.</summary>
    public List<string> Offered(CameraPart part, CameraSelection selection)
    {
        var others = Parts.Where(p => p != part).Select(p => (Part: p, Choices: Parse(selection, p)))
            .Where(o => cameras.Any(c => Fits(c, o.Part, o.Choices))) // a name that isn't there, such as a typing mistake, limits nothing
            .ToList();
        return cameras.Where(c => others.All(o => Fits(c, o.Part, o.Choices)))
            .Select(c => Value(c, part)).Distinct()
            .OrderBy(v => v == ChoiceList.None).ThenBy(v => v, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The selection after a new choice in <paramref name="changed"/>, which stays as it is. The other parts lose the
    /// values that don't go with it. Values that aren't in the database stay, and so do those to leave out ("not ...").
    /// </summary>
    public CameraSelection Follow(CameraPart changed, CameraSelection selection)
    {
        var fitting = Narrow(cameras, changed, Parse(selection, changed));
        foreach (var part in Parts.Where(p => p != changed))
        {
            var choices = Parse(selection, part);
            if (!choices.Except)
            {
                var kept = choices.Values.Where(v => HasValue(fitting, part, v) || !HasValue(cameras, part, v)).ToList();
                if (kept.Count < choices.Values.Count)
                    selection = With(selection, part, (choices = choices with { Values = kept }).ToString());
            }
            fitting = Narrow(fitting, part, choices);
        }
        return selection;
    }

    /// <summary>The cameras that fit the choices, or all of them when none does.</summary>
    private static IReadOnlyList<CameraInfo> Narrow(IReadOnlyList<CameraInfo> cameras, CameraPart part, ChoiceList choices) =>
        cameras.Where(c => Fits(c, part, choices)).ToList() is { Count: > 0 } fitting ? fitting : cameras;

    private static bool Fits(CameraInfo camera, CameraPart part, ChoiceList choices) =>
        choices.Values.Count == 0 || choices.Contains(Value(camera, part)) != choices.Except;

    private static bool HasValue(IEnumerable<CameraInfo> cameras, CameraPart part, string value) =>
        cameras.Any(c => Value(c, part).Equals(value, StringComparison.OrdinalIgnoreCase));

    private static string Value(CameraInfo camera, CameraPart part) => part switch
    {
        CameraPart.Camera => camera.Camera,
        CameraPart.Make => camera.Make,
        _ => camera.Model,
    } ?? ChoiceList.None;

    private static ChoiceList Parse(CameraSelection selection, CameraPart part) => ChoiceList.Parse(part switch
    {
        CameraPart.Camera => selection.Camera,
        CameraPart.Make => selection.Make,
        _ => selection.Model,
    }, names: true);

    private static CameraSelection With(CameraSelection selection, CameraPart part, string text) => part switch
    {
        CameraPart.Camera => selection with { Camera = text },
        CameraPart.Make => selection with { Make = text },
        _ => selection with { Model = text },
    };
}
