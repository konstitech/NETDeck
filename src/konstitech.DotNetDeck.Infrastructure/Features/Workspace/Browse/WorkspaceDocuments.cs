using System.Xml;
using System.Xml.Linq;
using konstitech.DotNetDeck.Application.Features.Workspace;

namespace konstitech.DotNetDeck.Infrastructure.Features.Workspace.Browse;

internal static class WorkspaceDocuments
{
    internal const int MaximumDocumentSize = 4_194_304;

    internal static ExplorerResult<XDocument> ReadXml(TextReader input, ExplorerError invalidDocument, ExplorerError limitExceeded)
    {
        BoundedReader bounded = new(input);
        try
        {
            using XmlReader reader = XmlReader.Create(bounded, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CloseInput = false
            });
            XDocument document = XDocument.Load(reader);
            while (reader.Read()) { }
            return ExplorerResult<XDocument>.Success(document);
        }
        catch (DocumentLimitException) { return ExplorerResult<XDocument>.Failure(limitExceeded); }
        catch (XmlException) { return ExplorerResult<XDocument>.Failure(invalidDocument); }
    }

}
