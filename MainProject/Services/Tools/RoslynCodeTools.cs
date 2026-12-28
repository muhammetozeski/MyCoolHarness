using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Uses Roslyn (<c>Microsoft.CodeAnalysis.CSharp</c>) to extract structured type, property, field, and method outlines from C# files.
/// </summary>
static class RoslynCodeTools
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    sealed record OutlineSymbol(
        string Kind,
        string Name,
        string Signature,
        int StartLine,
        int EndLine,
        IReadOnlyList<OutlineSymbol> Children);

    sealed record OutlineReport(
        string Path,
        int LineCount,
        int DiagnosticCount,
        IReadOnlyList<string> Namespaces,
        IReadOnlyList<OutlineSymbol> Symbols);

    /// <summary>Parses a C# source file and returns a JSON outline of its namespaces, types, members, and line spans.</summary>
    /// <param name="path">Absolute or workspace-relative path to a <c>.cs</c> file.</param>
    /// <param name="context">Active tool execution context.</param>
    /// <returns>Tool execution result containing the serialized Roslyn outline JSON.</returns>
    public static async Task<ToolExecutionResult> GetCodeOutlineAsync(string path, ToolExecutionContext context)
    {
        if (!FileSystemTools.TryResolvePath(path, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError);
        }

        if (!File.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "File not found", AffectedPath: fullPath, ErrorMessage: $"File not found: {fullPath}");
        }

        string source = await File.ReadAllTextAsync(fullPath, context.CancellationToken).ConfigureAwait(false);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview), fullPath, cancellationToken: context.CancellationToken);
        CompilationUnitSyntax root = tree.GetCompilationUnitRoot(context.CancellationToken);
        int lineCount = tree.GetText().Lines.Count;
        int diagnosticCount = tree.GetDiagnostics(context.CancellationToken).Count(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        List<string> namespaces = [];
        List<OutlineSymbol> symbols = [];
        CollectContainerMembers(root.Members, namespaces, symbols);

        OutlineReport report = new(fullPath, lineCount, diagnosticCount, namespaces, symbols);
        string json = JsonSerializer.Serialize(report, JsonOptions);
        return new ToolExecutionResult(
            true,
            json,
            $"Outline {Path.GetFileName(fullPath)} ({symbols.Count} top-level symbol(s), {lineCount} lines)",
            AffectedPath: fullPath);
    }

    static void CollectContainerMembers(SyntaxList<MemberDeclarationSyntax> members, List<string> namespaces, List<OutlineSymbol> destination)
    {
        foreach (MemberDeclarationSyntax member in members)
        {
            if (member is BaseNamespaceDeclarationSyntax namespaceDecl)
            {
                namespaces.Add(namespaceDecl.Name.ToString());
                CollectContainerMembers(namespaceDecl.Members, namespaces, destination);
            }
            else if (BuildSymbol(member) is { } symbol)
            {
                destination.Add(symbol);
            }
        }
    }

    static OutlineSymbol? BuildSymbol(MemberDeclarationSyntax member)
    {
        (int startLine, int endLine) = GetLineSpan(member);
        string mods = member.Modifiers.ToString();
        string prefix = string.IsNullOrWhiteSpace(mods) ? string.Empty : mods + " ";

        return member switch
        {
            TypeDeclarationSyntax typeDecl => BuildTypeSymbol(typeDecl, prefix, startLine, endLine),
            EnumDeclarationSyntax enumDecl => new OutlineSymbol(
                "enum",
                enumDecl.Identifier.Text,
                $"{prefix}enum {enumDecl.Identifier.Text}",
                startLine,
                endLine,
                enumDecl.Members.Select(static memberItem =>
                {
                    (int s, int e) = GetLineSpan(memberItem);
                    return new OutlineSymbol("enumMember", memberItem.Identifier.Text, memberItem.Identifier.Text, s, e, []);
                }).ToArray()),
            DelegateDeclarationSyntax del => new OutlineSymbol(
                "delegate",
                del.Identifier.Text,
                $"{prefix}delegate {del.ReturnType} {del.Identifier.Text}{del.ParameterList}",
                startLine,
                endLine,
                []),
            MethodDeclarationSyntax method => new OutlineSymbol(
                "method",
                method.Identifier.Text,
                $"{prefix}{method.ReturnType} {method.Identifier.Text}{method.TypeParameterList}{method.ParameterList}",
                startLine,
                endLine,
                []),
            ConstructorDeclarationSyntax ctor => new OutlineSymbol(
                "constructor",
                ctor.Identifier.Text,
                $"{prefix}{ctor.Identifier.Text}{ctor.ParameterList}",
                startLine,
                endLine,
                []),
            PropertyDeclarationSyntax property => new OutlineSymbol(
                "property",
                property.Identifier.Text,
                $"{prefix}{property.Type} {property.Identifier.Text}",
                startLine,
                endLine,
                []),
            EventFieldDeclarationSyntax eventField => new OutlineSymbol(
                "event",
                string.Join(", ", eventField.Declaration.Variables.Select(static v => v.Identifier.Text)),
                $"{prefix}event {eventField.Declaration.Type} {string.Join(", ", eventField.Declaration.Variables.Select(static v => v.Identifier.Text))}",
                startLine,
                endLine,
                []),
            FieldDeclarationSyntax field => new OutlineSymbol(
                field.Modifiers.Any(SyntaxKind.ConstKeyword) ? "const" : "field",
                string.Join(", ", field.Declaration.Variables.Select(static v => v.Identifier.Text)),
                $"{prefix}{field.Declaration.Type} {string.Join(", ", field.Declaration.Variables.Select(static v => v.Identifier.Text))}",
                startLine,
                endLine,
                []),
            _ => null
        };
    }

    static OutlineSymbol BuildTypeSymbol(TypeDeclarationSyntax typeDecl, string prefix, int startLine, int endLine)
    {
        List<OutlineSymbol> children = [];
        foreach (MemberDeclarationSyntax child in typeDecl.Members)
        {
            if (BuildSymbol(child) is { } childSymbol)
            {
                children.Add(childSymbol);
            }
        }

        string keyword = typeDecl.Keyword.Text;
        string baseClause = typeDecl.BaseList is null ? string.Empty : $" {typeDecl.BaseList}";
        return new OutlineSymbol(
            keyword,
            typeDecl.Identifier.Text,
            $"{prefix}{keyword} {typeDecl.Identifier.Text}{typeDecl.TypeParameterList}{baseClause}",
            startLine,
            endLine,
            children);
    }

    static (int StartLine, int EndLine) GetLineSpan(SyntaxNode node)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        return (span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1);
    }
}
