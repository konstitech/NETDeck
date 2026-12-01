using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;
using Mediator;

namespace konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;

public sealed record CreateCSharpTypeCommand(CSharpTypeTarget Target, CSharpTypeDraft Draft) : ICommand<ExplorerResult<string>>;
