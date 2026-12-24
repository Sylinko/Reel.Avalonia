using Everywhere.Chat;
using Everywhere.Views;

namespace Reel.Avalonia.Experiments.Everywhere;

// Historical control only. Explicit preparation bypasses normal coalescing.
internal sealed class PreparedReply
{
    private readonly ChatContext _context;
    private readonly AssistantChatMessage _answer = new() { IsBusy = true };
    private readonly AssistantChatMessageTextSpan _span = new();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _operation;

    public PreparedReply(ChatContext context, UserChatMessage question)
    {
        _context = context;
        var user = context.Data.StartTurn(question);
        context.Data.Append(user, _answer);
        _operation = context.ExecuteAsync(ct => _release.Task.WaitAsync(ct));
    }

    public Task InitializeAsync(CancellationToken token) => _context.Presentation.PrepareInitialWindowAsync(token);

    public async Task AppendAsync(string text, CancellationToken token)
    {
        _span.ContentMarkdownBuilder.Append(text);
        if (_span.ContentMarkdownBuilder.Version == 1)
        {
            _answer.AddSpan(_span);
            await _context.Presentation.PrepareInitialWindowAsync(token);
        }
        var row = _context.Presentation.Rows.OfType<AssistantTextOutputPresentationRow>().Single();
        await row.Markdown.PrepareAsync(token);
    }

    public async Task CompleteAsync()
    {
        if (!_release.Task.IsCompleted)
        {
            _span.FinishedAt = _answer.FinishedAt = DateTimeOffset.UtcNow;
            _release.SetResult();
        }
        await _operation;
        _answer.IsBusy = false;
    }
}
