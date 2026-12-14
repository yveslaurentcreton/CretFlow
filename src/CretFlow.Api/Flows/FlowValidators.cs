using FluentValidation;

namespace CretFlow.Api.Flows;

// The shape of the request. Whether the definition makes a valid flow is FlowDefinitionValidator's check. A null node
// or edge is refused by the list's rule: a child validator is not run for a null element.
internal sealed class SaveFlowDefinitionRequestValidator : AbstractValidator<SaveFlowDefinitionRequest>
{
    public const int MaximumNodes = 50;
    public const int MaximumEdges = 50;
    public const int NodeIdMaximumLength = 64;
    public const int NodeTypeMaximumLength = 100;

    public SaveFlowDefinitionRequestValidator()
    {
        RuleFor(request => request.ExpectedVersion).NotNull().GreaterThanOrEqualTo(1);
        RuleFor(request => request.Definition).NotNull();
        RuleFor(request => request.Name)
            .Must(name => name!.Trim() is { Length: > 0 and <= Flow.NameMaximumLength })
            .WithMessage($"A flow's name has 1 to {Flow.NameMaximumLength} characters.")
            .When(request => request.Name is not null);
        RuleFor(request => request.Definition!.Nodes)
            .NotNull()
            .Must(nodes => nodes!.Count <= MaximumNodes).WithMessage($"A flow has at most {MaximumNodes} nodes.")
            .When(request => request.Definition is not null);
        RuleForEach(request => request.Definition!.Nodes)
            .NotNull()
            .SetValidator(new NodeValidator())
            .When(request => request.Definition?.Nodes is not null);
        RuleFor(request => request.Definition!.Edges)
            .NotNull()
            .Must(edges => edges!.Count <= MaximumEdges).WithMessage($"A flow has at most {MaximumEdges} edges.")
            .When(request => request.Definition is not null);
        RuleForEach(request => request.Definition!.Edges)
            .NotNull()
            .SetValidator(new EdgeValidator())
            .When(request => request.Definition?.Edges is not null);
    }

    private sealed class NodeValidator : AbstractValidator<SaveFlowDefinitionRequest.NodeBody>
    {
        public NodeValidator()
        {
            RuleFor(node => node.Id).NotEmpty().MaximumLength(NodeIdMaximumLength);
            RuleFor(node => node.Type).NotEmpty().MaximumLength(NodeTypeMaximumLength);
            RuleFor(node => node.Position).NotNull();
            RuleFor(node => node.Position!.X).NotNull().Must(value => double.IsFinite(value!.Value)).When(node => node.Position is not null);
            RuleFor(node => node.Position!.Y).NotNull().Must(value => double.IsFinite(value!.Value)).When(node => node.Position is not null);
        }
    }

    private sealed class EdgeValidator : AbstractValidator<SaveFlowDefinitionRequest.EdgeBody>
    {
        public EdgeValidator()
        {
            RuleFor(edge => edge.From).NotEmpty().MaximumLength(NodeIdMaximumLength);
            RuleFor(edge => edge.To).NotEmpty().MaximumLength(NodeIdMaximumLength);
        }
    }
}
