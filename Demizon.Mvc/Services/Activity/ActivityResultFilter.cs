using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Demizon.Mvc.Services.Activity;

/// <summary>Keeps the reason of a refusal for the journal while it is still an object, before it becomes a response.</summary>
public sealed class ActivityResultFilter : IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (ActivityScope.Current is { } scope && context.Result is ObjectResult { StatusCode: >= 400, Value: { } value })
            scope.ResponseText = Describe(value, context.ModelState);
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    private static string? Describe(object value, ModelStateDictionary modelState) => value switch
    {
        string text => text,
        ValidationProblemDetails problem => WithoutValues(
            string.Join("; ", problem.Errors.Select(e => $"{e.Key}: {Message(e.Key, e.Value)}")), modelState),
        ProblemDetails problem => problem.Detail ?? problem.Title,
        // The controllers answer with an anonymous { error }.
        _ => value.GetType().GetProperty("error")?.GetValue(value) as string,
    };

    /// <summary>The key of an error in the JSON itself is its path, and the message may quote a piece of the body.</summary>
    private static string Message(string key, string[] messages) =>
        key.StartsWith('$') ? "neplatný JSON" : string.Join(" ", messages);

    /// <summary>"The value 'abc' is not valid." repeats what came in the query string.</summary>
    private static string WithoutValues(string text, ModelStateDictionary modelState) => modelState.Values
        .Select(entry => entry.AttemptedValue)
        .Where(attempted => !string.IsNullOrEmpty(attempted))
        .Aggregate(text, (result, attempted) => result.Replace($"'{attempted}'", "'…'"));
}
