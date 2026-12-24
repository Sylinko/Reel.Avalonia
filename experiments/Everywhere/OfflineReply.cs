using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Everywhere.AI;
using Everywhere.Chat;
using Everywhere.Configuration;
using Everywhere.Harness;
using MEAI = Microsoft.Extensions.AI;

namespace Reel.Avalonia.Experiments.Everywhere;

// Supply a text turn and a model stream. Everywhere assembles the reply, dispatches
// notifications, schedules Markdown updates and completes the operation.
internal sealed class OfflineReply : IModelSessionFactory, MEAI.IChatClient
{
    public Task Ready => _ready.Task;
    public int Consumed => Volatile.Read(ref _consumed);

    private readonly Channel<string> _chunks = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true, SingleWriter = true
    });
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _consumed;

    public Task Start(ChatContext context, IChatService service, Assistant assistant, UserChatMessage question)
    {
        // SendMessageAsync first advances the desktop Automation Host, deliberately
        // absent from ModTestHost. Enter at its normal text-generation boundary.
        var user = context.Data.StartTurn(question);
        var node = context.Data.Append(user, new AssistantChatMessage { IsBusy = true });
        return context.ExecuteAsync(async token =>
        {
            var result = await service.GenerateAsync(context, assistant, node, CompressionBoundary.Before(user),
                enableNotifications: false, cancellationToken: token);
            if (result.Error != null)
            {
                throw new InvalidOperationException("Offline generation failed.", result.Error);
            }
        });
    }

    public void Offer(string text)
    {
        if (!_chunks.Writer.TryWrite(text))
        {
            throw new InvalidOperationException("The model stream has already closed.");
        }
    }

    public void Complete() => _chunks.Writer.TryComplete();

    public ModelSession Create(Assistant assistant) => new Session(assistant.Configuration, this);

    public async IAsyncEnumerable<MEAI.ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<MEAI.ChatMessage> messages, MEAI.ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!_ready.TrySetResult())
        {
            throw new InvalidOperationException("Expected exactly one offline streaming request.");
        }

        await foreach (var text in _chunks.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return new MEAI.ChatResponseUpdate(MEAI.ChatRole.Assistant, text);
            // The consumer requested its next update. This is not a render receipt.
            Interlocked.Increment(ref _consumed);
        }
    }

    public Task<MEAI.ChatResponse> GetResponseAsync(IEnumerable<MEAI.ChatMessage> messages,
        MEAI.ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The shot expects a streaming response.");

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() => Complete();

    private sealed class Session(AssistantConfiguration configuration, MEAI.IChatClient client)
        : ModelSession(configuration, new ModelConnection(
            ModelProviderSchema.OpenAI, "https://example.invalid", null, new HttpClient(), null, RequestMaxRetries: 0))
    {
        public override MEAI.IChatClient ChatClient => client;
        public override string Dialect => "openai";
    }
}
