using System.Windows.Input;
using TeachingStudio.App.Mvvm;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// An AI assistant wants something the user has not allowed yet: a small window asks. Either whether it may work in
/// ShowBright at all, which is kept, or whether viewers may see something else, which holds for this one time.
/// </summary>
public sealed class AssistantQuestionViewModel
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="who">The assistant.</param>
    /// <param name="wish">What viewers would see; null when it wants to work in ShowBright.</param>
    public AssistantQuestionViewModel(string who, string? wish)
    {
        (Who, Wish) = (who, wish);
        AllowCommand = new RelayCommand(() => Answer(true));
        DenyCommand = new RelayCommand(() => Answer(false));
    }

    public string Who { get; }
    public string? Wish { get; }
    public bool IsAboutViewers => Wish is not null;
    public string Title => IsAboutViewers ? $"{Who} wants to change what viewers see" : $"{Who} wants to work in ShowBright";
    public string Text => Wish ?? "It adds, changes, arranges and removes scenes for you, and prepares sessions. What viewers see stays as it is.";
    public string? Details => IsAboutViewers ? null
        : "For that it gets to know what is on your panel, your sessions with their notes, the titles of your open windows and the names of your programs.";

    /// <summary>For what viewers see: it does not ask the next time.</summary>
    public bool Always { get; set; }

    public ICommand AllowCommand { get; }
    public ICommand DenyCommand { get; }

    /// <summary>True when the user agrees. Cancelled when nobody waits for the answer any more.</summary>
    public Task<bool> Answered => _answer.Task;
    /// <summary>The window can go.</summary>
    public event Action? Closed;

    public void Answer(bool allowed)
    {
        if (_answer.TrySetResult(allowed)) Closed?.Invoke();
    }

    /// <summary>Nobody waits for the answer any more: a late click would do nothing.</summary>
    public void Withdraw()
    {
        if (_answer.TrySetCanceled()) Closed?.Invoke();
    }
}
