using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIns.Platform.Contracts.Api;
using CoreIns.Platform.Errors;
using CoreIns.SharedKernel;
using CoreIns.SharedKernel.Identifiers;
using CoreIns.SharedKernel.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Platform.Expressions;

/// <summary>What went wrong with an expression (decides the HTTP error).</summary>
public enum ExpressionFailure
{
    /// <summary>It runs.</summary>
    None,

    /// <summary>The declared types or the inputs are not usable (a request error).</summary>
    BadRequest,

    /// <summary>The expression does not parse or type-check.</summary>
    Type,

    /// <summary>A step, time, size or depth budget was exceeded.</summary>
    Cost,

    /// <summary>Any other evaluation failure (division by zero, null value, ...).</summary>
    Evaluation,
}

/// <summary>One diagnostic of the rule engine.</summary>
/// <param name="Code">Stable engine code (for example <c>RULE-UNKNOWN-IDENTIFIER</c>).</param>
/// <param name="Message">Message.</param>
/// <param name="Line">Line of the position, when known.</param>
/// <param name="Column">Column of the position, when known.</param>
public sealed record ExpressionDiagnostic(string Code, string Message, int? Line, int? Column);

/// <summary>The outcome of checking or evaluating an expression.</summary>
public sealed record ExpressionOutcome
{
    /// <summary>The failure kind (<see cref="ExpressionFailure.None"/> when it compiled and, if asked, evaluated).</summary>
    public ExpressionFailure Failure { get; init; }

    /// <summary>Result type of the expression when it compiled.</summary>
    public string? ResultType { get; init; }

    /// <summary>Content hash of the compiled expression.</summary>
    public string? ContentHash { get; init; }

    /// <summary>Diagnostics (compile errors, or the evaluation error).</summary>
    public IReadOnlyList<ExpressionDiagnostic> Errors { get; init; } = [];

    /// <summary>The value, when evaluated.</summary>
    public JsonNode? Value { get; init; }
}

/// <summary>
/// The rule-expression engine behind <c>plt.Expression.*</c> (REQ-PLT-364). The Host implements it over <c>CoreIns.Rules</c>
/// (the platform itself does not reference the rule engine).
/// </summary>
public interface IExpressionEngine
{
    /// <summary>Compiles the expression against the declared types, and evaluates it against <paramref name="inputs"/> when <paramref name="evaluate"/> is set.</summary>
    ExpressionOutcome Run(string expression, IReadOnlyDictionary<string, string> declaredTypes, JsonElement? inputs, bool evaluate);
}

internal static class ExpressionPermissions
{
    public const string Check = "plt.Expression.check";
    public const string Evaluate = "plt.Expression.evaluate";
}

internal static class ExpressionApi
{
    public const int MaxDeclaredTypes = 64;

    public static ExpressionTypeCheck ToView(ExpressionOutcome outcome) => new()
    {
        Valid = outcome.Failure == ExpressionFailure.None,
        ResultType = outcome.ResultType,
        ContentHash = outcome.ContentHash,
        Errors = [.. outcome.Errors.Select(e => new Contracts.Api.ExpressionDiagnostic { Code = e.Code, Message = e.Message, Line = e.Line, Column = e.Column })],
    };

    public static DomainError? Refuse(string? expression, IReadOnlyDictionary<string, string>? declaredTypes) =>
        string.IsNullOrWhiteSpace(expression) || expression.Length > 8192
            ? DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, "expression is required and at most 8192 characters.")
            : declaredTypes is { Count: > MaxDeclaredTypes }
                ? DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, $"At most {MaxDeclaredTypes} declared types.")
                : null;

    public static DomainError Error(ExpressionOutcome outcome)
    {
        var detail = string.Join("; ", outcome.Errors.Select(e => e.Line is { } line ? $"{e.Code} at {line}:{e.Column}: {e.Message}" : $"{e.Code}: {e.Message}"));
        return outcome.Failure switch
        {
            ExpressionFailure.Type => DomainError.Of(ModuleCode.PLT, "EXPRESSION-TYPE", detail),
            ExpressionFailure.Cost => DomainError.Of(ModuleCode.PLT, "EXPRESSION-COST", detail),
            ExpressionFailure.Evaluation => DomainError.Of(ModuleCode.PLT, "EXPRESSION-EVALUATION", detail),
            _ => DomainError.Of(ModuleCode.PLT, PlatformErrors.Validation, detail),
        };
    }
}

/// <summary>REST facade of the expression language (BO-PLT-09): type-check and evaluate an expression. Read-only, no state.</summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class ExpressionsController(IExpressionEngine engine) : ControllerBase
{
    /// <summary>plt.Expression.check: the type-check result (an invalid expression is a 200 with <c>valid: false</c>).</summary>
    [HttpPost("expressions/check")]
    [Authorize(Policy = ExpressionPermissions.Check)]
    public IResult Check([FromBody] ExpressionCheckRequest body)
    {
        if (ExpressionApi.Refuse(body.Expression, body.DeclaredTypes) is { } refusal)
        {
            return Fail<ExpressionCheckResponse>(refusal);
        }

        var outcome = engine.Run(body.Expression, body.DeclaredTypes ?? new Dictionary<string, string>(), null, evaluate: false);
        return outcome.Failure == ExpressionFailure.BadRequest
            ? Fail<ExpressionCheckResponse>(ExpressionApi.Error(outcome))
            : Respond(new ExpressionCheckResponse { TypeCheckResult = ExpressionApi.ToView(outcome) });
    }

    private IResult Fail<T>(DomainError error) => ((Result<T>)error).ToHttpResult(HttpContext);

    private IResult Respond<T>(T value) => ((Result<T>)value).ToHttpResult(HttpContext);

    /// <summary>plt.Expression.evaluate.</summary>
    [HttpPost("expressions/evaluate")]
    [Authorize(Policy = ExpressionPermissions.Evaluate)]
    public IResult Evaluate([FromBody] ExpressionEvaluateRequest body)
    {
        if (ExpressionApi.Refuse(body.Expression, body.DeclaredTypes) is { } refusal)
        {
            return Fail<ExpressionEvaluateResponse>(refusal);
        }

        var outcome = engine.Run(body.Expression, body.DeclaredTypes ?? new Dictionary<string, string>(), body.Inputs, evaluate: true);
        if (outcome.Failure != ExpressionFailure.None)
        {
            return Fail<ExpressionEvaluateResponse>(ExpressionApi.Error(outcome));
        }

        using var document = JsonDocument.Parse(outcome.Value?.ToJsonString() ?? "null");
        return Respond(new ExpressionEvaluateResponse
        {
            TypeCheckResult = ExpressionApi.ToView(outcome),
            Value = document.RootElement.Clone(),
        });
    }
}
