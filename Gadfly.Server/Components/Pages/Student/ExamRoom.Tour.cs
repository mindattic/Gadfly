using Gadfly.Engine;
using Gadfly.Server.Tours;
using Gadfly.Server.Verification;
using Microsoft.AspNetCore.Components;

namespace Gadfly.Server.Components.Pages.Student;

/// <summary>
/// The recorded tour in the exam room (GAD-T1130): when the tour's simulated examinee (<see cref="TourSettings"/>) sits the exam, no
/// microphone, camera or examiner connection is asked for, answers are typed, and the room answers itself. Each question gets
/// <see cref="TourExaminee.AnswerAsync"/>'s answer, typed into the answer box at <see cref="TourSettings.CharsPerSecond"/> and handed in as
/// any typed answer is; after <see cref="TourSettings.MaxTurns"/> answers the exam ends, the closing reflection is answered the same way,
/// and the ended card moves on to the results and history pages (<c>TourNext</c>).
/// </summary>
public partial class ExamRoom
{
    [Inject] private TourSettings TourConfig { get; set; } = default!;
    [Inject] private TourState TourState { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;

    private bool tourMode, tourRunning;
    private readonly List<TourExchange> tourExchanges = [];

    /// <summary>Typed answers and an examiner already "on", so the room never waits for devices that the tour does not use.</summary>
    private void LoadTour()
    {
        tourMode = TourConfig.IsTourStudent(TourState, Tenant.UserId);
        if (!tourMode) return;
        typedAnswers = true;
        voiceOn = true;
    }

    private async Task RunTourAsync()
    {
        if (!tourMode || tourRunning) return;
        tourRunning = true;
        var examinee = Services.GetRequiredService<TourExaminee>();
        var answered = 0;
        var retries = 0;
        try
        {
            while (!stop.IsCancellationRequested && phase is not (Phase.Ended or Phase.NotFound))
            {
                await Task.Delay(TimeSpan.FromSeconds(TourConfig.ReadSeconds), stop.Token);
                if (busy) continue;
                switch (phase)
                {
                    case Phase.Answering when answered >= TourConfig.MaxTurns && step is { Verification: null }:
                        if (Tenant.OrganizationId is { } org && Tenant.UserId is { } user)
                            await RunStepAsync(ThinkingAbout.Finish, () => Sessions.EndAsync(org, SessionId, user, EndReason.TurnLimit));
                        break;
                    case Phase.Answering when step is { Verification: null, Question: { } question }:
                        if (!examinerHasSpoken) await OnExaminerSpeaksAsync();   // starts the held exam clock, as the spoken question would
                        var answer = await examinee.AnswerAsync(question, tourExchanges, stop.Token);
                        await TypeForTourAsync(answer, shown => typedAnswer = shown);
                        OnTyped();
                        tourExchanges.Add(new TourExchange(question, answer));
                        answered++;
                        await SubmitTypedAsync();
                        break;
                    case Phase.Answering when step?.Verification is { Kind: ResponseLedger.MeaningKind } request:
                        var reply = await examinee.AnswerAsync(request.Prompt, tourExchanges, stop.Token);
                        await TypeForTourAsync(reply, shown => extraText = shown);
                        await ClarifyTypedAsync(request);
                        break;
                    case Phase.Reflecting when step?.Reflection is { } reflection:
                        var said = await examinee.AnswerAsync(reflection, tourExchanges, stop.Token);
                        await TypeForTourAsync(said, shown => typedReflection = shown);
                        await SubmitTypedReflectionAsync();
                        break;
                    case Phase.Error when retries++ < 3:
                        await RetryAsync();
                        break;
                    case Phase.Error:
                        return;
                }
                StateHasChanged();
            }
            StateHasChanged();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.LogError(ex, "The tour stopped in session {SessionId}.", SessionId);
        }
        finally
        {
            tourRunning = false;
        }
    }

    /// <summary>Shows <paramref name="text"/> arriving a word at a time, at the tour's typing pace.</summary>
    private async Task TypeForTourAsync(string text, Action<string> show)
    {
        foreach (var (shown, delay) in TypingPace.Frames(text, TourConfig.CharsPerSecond))
        {
            await Task.Delay(delay, stop.Token);
            show(shown);
            StateHasChanged();
        }
    }
}
