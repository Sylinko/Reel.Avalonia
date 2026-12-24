using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Everywhere.AI;
using Everywhere.Chat;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Harness;
using Everywhere.I18N;
using Everywhere.Modding.Testing;
using Everywhere.StrategyEngine;
using Everywhere.Views;
using LiveMarkdown.Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reel.Avalonia.Experiments.Everywhere;
using Tabler.Avalonia;

namespace Reel.Avalonia.Samples.Everywhere;

// Host-specific setup. The recorder has no access to the chat model or renderer.
internal sealed class ChatFixture
{
    public ChatWindow Window { get; }
    public OfflineReply Model { get; }
    public Task Generation { get; private set; } = Task.CompletedTask;

    private readonly ChatContext _context;
    private readonly IChatService _service;
    private readonly CustomAssistant _assistant;

    private ChatFixture(IServiceProvider services, OfflineReply model)
    {
        var app = Application.Current ?? throw new InvalidOperationException("Missing Headless application.");
        LocaleManager.CurrentLocale = LocaleName.ZhHans;
        app.RequestedThemeVariant = ThemeVariant.Light;
        app.Styles.Insert(1, new StyleInclude(new Uri("avares://Everywhere.Core/App.axaml"))
        {
            Source = new Uri("avares://LiveMarkdown.Avalonia/Styles.axaml")
        });
        AppearanceManager.Shared.FontFamily = "MiSans";
        AppearanceManager.Shared.FontSize = 16;
        AppearanceManager.Shared.UpdateAccentColor(null);

        _assistant = new CustomAssistant
        {
            Name = "通用助手",
            Configuration = new AdvancedAssistantConfiguration { ModelId = "offline-shot" },
            IsToolCallEnabled = false,
            Icon = new ColoredIcon(ColoredIconType.Tabler, Colors.White, Color.Parse("#7462D6")) { Kind = TablerIconKind.Planet }
        };
        var settings = services.GetRequiredService<Settings>();
        settings.ChatWindow.AutomaticallyGenerateTitle = false;
        settings.Model.CustomAssistants.Add(_assistant);
        settings.Model.SelectedCustomAssistant = _assistant;
        Model = model;
        _service = services.GetRequiredService<IChatService>();
        _context = services.GetRequiredService<IChatContextManager>().Current;
        Window = services.GetRequiredService<ChatWindow>();
        Window.Initialize();
        Window.SizeToContent = SizeToContent.Manual;
        Window.Width = 600;
        Window.Height = 360;
        Window.IsWindowPinned = false;
    }

    public static async Task RunAsync(Func<ChatFixture, Task> record)
    {
        // This single-shot process must not pick up developer profile overrides.
        foreach (var key in new[] { "EVERYWHERE_DATA_DIR", "EVERYWHERE_CACHE_DIR", "EVERYWHERE_USER_DIR" })
        {
            Environment.SetEnvironmentVariable(key, null);
        }

        using var model = new OfflineReply();
        await ModTestHost.RunAsync(async host =>
        {
            var chat = new ChatFixture(host.Services, model);
            try
            {
                await record(chat);
            }
            finally
            {
                try
                {
                    model.Complete();
                    if (!chat.Generation.IsCompleted)
                    {
                        chat._context.Cancel();
                    }
                    await chat.Generation.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (OperationCanceledException) when (chat.Generation.IsCanceled)
                {
                    // Preserve the recording failure that prompted cancellation.
                }
                finally
                {
                    chat.Window.Close();
                }
            }
        }, new ModTestHostOptions
        {
            ShouldAutoLoadStagedMods = false,
            ConfigureServices = services =>
            {
                services.RemoveAll<IStrategyProvider>();
                services.RemoveAll<IModelSessionFactory>();
                services.AddSingleton<IModelSessionFactory>(model);
            }
        });
    }

    public async Task BeginReplyAsync(string question)
    {
        Generation = Model.Start(_context, _service, _assistant, new UserChatMessage(question, []));
        if (await Task.WhenAny(Model.Ready, Generation).WaitAsync(TimeSpan.FromSeconds(15)) == Generation)
        {
            await Generation;
            throw new InvalidOperationException("Generation ended without calling the offline model.");
        }
    }

    public void VerifyReply(string markdown, int count)
    {
        // This script uses bold text and a numbered list. Neither marker appears in the laid-out text.
        var expected = Regex.Replace(markdown, @"(?m)^\d+\. |\*\*|\n", "");
        var row = _context.Presentation.Rows.OfType<AssistantTextOutputPresentationRow>().Single();
        var source = row.TextSpan.ContentMarkdownBuilder;
        var viewport = Window.FindControl<ScrollViewer>("ChatMessageScrollViewer")
            ?? throw new InvalidOperationException("Missing transcript.");
        var renderer = viewport.GetVisualDescendants().OfType<BetterMarkdownRenderer>().Single(r => r.IsEffectivelyVisible);
        var blocks = renderer.GetVisualDescendants().OfType<MarkdownTextBlock>().Where(b => b.IsEffectivelyVisible);
        var layout = string.Concat(blocks.Select(b => b.LayoutText));
        if (_context.IsBusy || Model.Consumed != count || source.CaptureSnapshot().Text != markdown ||
            renderer.DocumentUpdate?.Version != source.Version || layout != expected)
        {
            throw new InvalidOperationException($"Incomplete reply: {Model.Consumed}/{count} fragments, layout: {layout}");
        }
        Console.WriteLine($"Delivered {count} fragments; layout: {layout}");
    }
}
