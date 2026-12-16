using Shared.Contracts.Dtos;

namespace Document.Api.Endpoints;

internal static class RequestValidation
{
    private const int TitleMaxLength = 250;
    private const int ContentMaxLength = 20_000;
    private const int UserNameMaxLength = 100;
    private const int CommentMaxLength = 1_000;

    public static Dictionary<string, string[]> ValidateCreateDocument(CreateDocumentRequest request)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        AddRequired(errors, "title", request.Title, TitleMaxLength);
        AddRequired(errors, "content", request.Content, ContentMaxLength);
        AddRequired(errors, "createdBy", request.CreatedBy, UserNameMaxLength);
        AddRequired(errors, "assignedApprover", request.AssignedApprover, UserNameMaxLength);
        return errors;
    }

    public static Dictionary<string, string[]> ValidateWorkflowAction(
        WorkflowActionRequest request,
        bool requireComment)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        AddRequired(errors, "actor", request.Actor, UserNameMaxLength);

        if (string.IsNullOrWhiteSpace(request.Comment))
        {
            if (requireComment)
                errors["comment"] = ["A rejection reason is required."];
        }
        else if (request.Comment.Length > CommentMaxLength)
        {
            errors["comment"] = [$"Comment must be {CommentMaxLength} characters or fewer."];
        }

        return errors;
    }

    private static void AddRequired(
        IDictionary<string, string[]> errors,
        string field,
        string? value,
        int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors[field] = ["This field is required."];
        }
        else if (value.Length > maxLength)
        {
            errors[field] = [$"This field must be {maxLength} characters or fewer."];
        }
    }
}
