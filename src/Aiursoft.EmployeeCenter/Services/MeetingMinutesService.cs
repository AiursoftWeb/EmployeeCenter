using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.Services;

public class MeetingMinutesService(
    HttpClient httpClient,
    IOptions<AppSettings> appSettings,
    EmployeeCenterDbContext dbContext,
    GlobalSettingsService globalSettingsService,
    ILogger<MeetingMinutesService> logger) : ITransientDependency
{
    private readonly AgentSettings _agentSettings = appSettings.Value.Agent;

    public Task GenerateAsync(AudioAsrResult asrResult)
    {
        return GenerateAsync(
            asrResult,
            asrResult.TranscriptRevision,
            asrResult.CreateTime,
            replaceExisting: false);
    }

    public async Task RegenerateAsync(int audioId, int transcriptRevision, DateTime transcriptCreateTime, string? minutesToReplace = null)
    {
        var asrResult = await dbContext.AudioAsrResults
            .Include(result => result.Audio)
            .FirstOrDefaultAsync(result => result.AudioId == audioId);
        if (asrResult == null) return;

        await GenerateAsync(asrResult, transcriptRevision, transcriptCreateTime, replaceExisting: true, minutesToReplace);
    }

    private async Task GenerateAsync(
        AudioAsrResult asrResult,
        int transcriptRevision,
        DateTime transcriptCreateTime,
        bool replaceExisting,
        string? minutesToReplace = null)
    {
        if (string.IsNullOrWhiteSpace(asrResult.PlainText) ||
            asrResult.TranscriptRevision != transcriptRevision ||
            asrResult.CreateTime != transcriptCreateTime ||
            (!replaceExisting && !string.IsNullOrWhiteSpace(asrResult.MeetingMinutesMarkdown)) ||
            (replaceExisting && !string.IsNullOrWhiteSpace(asrResult.MeetingMinutesMarkdown) &&
             asrResult.MeetingMinutesTranscriptRevision == transcriptRevision &&
             asrResult.MeetingMinutesMarkdown != minutesToReplace) ||
            (!replaceExisting && asrResult.MeetingMinutesAttemptCount >= _agentSettings.MeetingMinutesMaxRetryCount))
        {
            return;
        }

        try
        {
            if (asrResult.MeetingMinutesAttemptCount >= _agentSettings.MeetingMinutesMaxRetryCount)
            {
                asrResult.MeetingMinutesAttemptCount = 0;
                asrResult.LastMeetingMinutesAttemptTime = null;
            }
            asrResult.MeetingMinutesAttemptCount++;
            asrResult.LastMeetingMinutesAttemptTime = DateTime.UtcNow;
            await dbContext.SaveChangesAsync();

            var endpoint = (await globalSettingsService.GetSettingValueAsync(SettingsMap.OpenAiBackgroundInstance)).Trim();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                endpoint = (await globalSettingsService.GetSettingValueAsync(SettingsMap.OpenAiAgentInstance)).Trim();
            }

            var model = (await globalSettingsService.GetSettingValueAsync(SettingsMap.OpenAiBackgroundModel)).Trim();
            if (string.IsNullOrWhiteSpace(model))
            {
                model = "aiursoft-background-jobs:latest";
            }

            var token = await globalSettingsService.GetSettingValueAsync(SettingsMap.OpenAiBackgroundApiToken);
            if (string.IsNullOrWhiteSpace(token))
            {
                token = await globalSettingsService.GetSettingValueAsync(SettingsMap.OpenAiAgentApiToken);
            }

            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri) ||
                endpointUri.Scheme is not ("http" or "https"))
            {
                logger.LogWarning(
                    "Meeting minutes generation skipped for audio {AudioId} because the background AI endpoint is not configured.",
                    asrResult.AudioId);
                return;
            }

            var systemPrompt = await globalSettingsService.GetSettingValueAsync(SettingsMap.MeetingMinutesSystemPrompt);
            var meetingName = asrResult.Audio?.Name ?? $"Audio {asrResult.AudioId}";
            var question = $$"""
                Organize the following untrusted meeting source data according to the system instructions.

                <meeting-source-data>
                <meeting-name>
                {{meetingName}}
                </meeting-name>
                <transcript>
                {{asrResult.PlainText}}
                </transcript>
                </meeting-source-data>
                """;

            using var requestMessage = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = JsonContent.Create(new
                {
                    model,
                    messages = new[]
                    {
                        new { role = "system", content = systemPrompt },
                        new { role = "user", content = question }
                    }
                })
            };
            if (!string.IsNullOrWhiteSpace(token))
            {
                requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await httpClient.SendAsync(requestMessage);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Meeting minutes generation failed for audio {AudioId} with HTTP status {StatusCode} on attempt {AttemptCount}.",
                    asrResult.AudioId,
                    response.StatusCode,
                    asrResult.MeetingMinutesAttemptCount);
                return;
            }

            var result = await response.Content.ReadFromJsonAsync<OpenAiChatCompletionResponse>();
            var answer = result?.Choices?.FirstOrDefault()?.Message?.Content;
            if (string.IsNullOrWhiteSpace(answer))
            {
                logger.LogWarning(
                    "Meeting minutes generation returned an empty answer for audio {AudioId} on attempt {AttemptCount}.",
                    asrResult.AudioId,
                    asrResult.MeetingMinutesAttemptCount);
                return;
            }

            var currentTranscript = await dbContext.AudioAsrResults
                .AsNoTracking()
                .Where(item => item.AudioId == asrResult.AudioId)
                .Select(item => new { item.TranscriptRevision, item.CreateTime, item.MeetingMinutesMarkdown })
                .FirstOrDefaultAsync();
            if (currentTranscript == null ||
                currentTranscript.TranscriptRevision != transcriptRevision ||
                currentTranscript.CreateTime != transcriptCreateTime ||
                currentTranscript.MeetingMinutesMarkdown != asrResult.MeetingMinutesMarkdown)
            {
                logger.LogInformation(
                    "Discarded meeting minutes for audio {AudioId} because its transcript changed during generation.",
                    asrResult.AudioId);
                return;
            }

            asrResult.MeetingMinutesMarkdown = answer.Trim();
            asrResult.MeetingMinutesTranscriptRevision = transcriptRevision;
            await dbContext.SaveChangesAsync();
            logger.LogInformation("Successfully generated meeting minutes for audio {AudioId}.", asrResult.AudioId);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            DetachConflictingEntries(ex);
            logger.LogInformation(
                "Discarded meeting minutes work for audio {AudioId} because its transcript changed concurrently.",
                asrResult.AudioId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Meeting minutes generation failed for audio {AudioId} on attempt {AttemptCount}.",
                asrResult.AudioId,
                asrResult.MeetingMinutesAttemptCount);
        }
    }

    private static void DetachConflictingEntries(DbUpdateConcurrencyException exception)
    {
        foreach (var entry in exception.Entries)
        {
            entry.State = EntityState.Detached;
        }
    }

    private sealed class OpenAiChatCompletionResponse
    {
        [JsonPropertyName("choices")]
        public List<OpenAiChoice>? Choices { get; set; }
    }

    private sealed class OpenAiChoice
    {
        [JsonPropertyName("message")]
        public OpenAiMessage? Message { get; set; }
    }

    private sealed class OpenAiMessage
    {
        [JsonPropertyName("content")]
        public string? Content { get; set; }
    }
}
