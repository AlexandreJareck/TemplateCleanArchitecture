using System.Text.Json;
using System.Text.Json.Serialization;
using Template.Application.Common.Results;

namespace Template.WebApi.Infrastructure.Http;

/// <summary>
/// Answers <c>400</c> when the query string carries a NUL character. PostgreSQL text cannot store or compare
/// it, so the value would otherwise surface as an unexpected database error. Kestrel already refuses it in the path, and
/// JSON bodies are covered by <see cref="TextJsonConverter"/>.
/// </summary>
public sealed class NullCharacterMiddleware(RequestDelegate next, ApiResultMapper resultMapper)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Query.Any(pair => HasNull(pair.Key) || pair.Value.Any(HasNull)))
        {
            var problem = resultMapper.CreateStatusProblem(StatusCodes.Status400BadRequest, context);
            problem.Detail = "The request contains a character that is not allowed.";
            problem.Extensions["code"] = ProblemCodes.Validation;
            await resultMapper.WriteAsync(context, problem);
            return;
        }

        await next(context);
    }

    private static bool HasNull(string? value) => value?.Contains('\0', StringComparison.Ordinal) == true;
}

/// <summary>
/// Reads JSON strings like the default converter and refuses text PostgreSQL cannot store: the NUL character and
/// incomplete UTF-16 surrogate pairs. The failure is a <see cref="JsonException"/>, which MVC reports as a validation
/// error of the affected field.
/// </summary>
public sealed class TextJsonConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException();
        return ReadText(ref reader);
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadText(ref reader);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);

    private static string ReadText(ref Utf8JsonReader reader)
    {
        string text;
        try
        {
            text = reader.GetString()!;
        }
        catch (InvalidOperationException error)
        {
            throw new JsonException("The text is not valid Unicode.", error);
        }

        return text.Contains('\0', StringComparison.Ordinal)
            ? throw new JsonException("The text contains a character that is not allowed.")
            : text;
    }
}
