using System.Windows.Input;

namespace MeloPix;

/// <summary>One picture of the phone's screen and what to do there. The label has the same number as the instructions on the page.</summary>
public sealed record GuideStep(string Label, string Heading, string Text, string Picture);

/// <summary>The steps on the phone while photos are sent, one at a time.</summary>
public sealed class GuideViewModel : Observable
{
    private int _index;

    public GuideViewModel()
    {
        BackCommand = new Command(() => Index--, () => Index > 0);
        NextCommand = new Command(() => Index++, () => !IsLast);
    }

    public IReadOnlyList<GuideStep> Steps { get; } =
    [
        Step(1, "Step 1 of 4", "Scan the code", $"Click Send in the program. Point the {Device.Name}'s camera at the code there and tap the link that appears."),
        Step(2, "If Safari shows a warning · 1 of 3", "Tap Show Details", "Safari warns because the page comes from your PC and not from a website. This usually happens only the first time. If you see a Save button instead, go on with step 2."),
        Step(3, "If Safari shows a warning · 2 of 3", "Tap the visit this website link", "The link is at the end of the text. Only do this right after scanning the code in this program."),
        Step(4, "If Safari shows a warning · 3 of 3", "Tap Visit Website to confirm", "Safari asks once more."),
        Step(5, "Step 2 of 4", "Tap the pink Save button", "Wait until it is pink. The photos are being fetched from your PC first."),
        Step(6, "Step 3 of 4", "Choose Save Images", "It is called Save Items when there are videos too. Many photos come in several sets: repeat steps 2 and 3 for each."),
        Step(7, "Step 4 of 4", "Wait for Finished", "When the page shows Finished, the photos are in the Library, sorted by the date they were taken. You can then close the page."),
    ];

    private static GuideStep Step(int number, string label, string heading, string text) => new(label, heading, text, $"/MeloPix;component/Guide/{number}.jpg");

    public ICommand BackCommand { get; }
    public ICommand NextCommand { get; }

    public int Index
    {
        get => _index;
        set
        {
            if (!Set(ref _index, Math.Clamp(value, 0, Steps.Count - 1))) return;
            foreach (string name in new[] { nameof(Current), nameof(IsLast), nameof(Done) }) Notify(name);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public GuideStep Current => Steps[Index];
    public int Done => Index + 1;
    public bool IsLast => Index == Steps.Count - 1;
}
