using konstitech.DotNetDeck.Domain.Workspace.CSharpTypes;

namespace konstitech.DotNetDeck.Application.Features.Workspace.CreateCSharpType;

public sealed record CreateCSharpTypeCommand(CSharpTypeTarget Target, CSharpTypeDraft Draft);
