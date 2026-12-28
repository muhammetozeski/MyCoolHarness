using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MyCoolHarness.Verification;

/// <summary>Enforces member-level coding principles using Roslyn syntax analysis.</summary>
static class RoslynMemberRules
{
    /// <summary>Flags redundant <c>private</c> modifiers on class, struct, or record members whose default access is already private.</summary>
    /// <param name="file">Parsed C# source file.</param>
    /// <param name="violations">Destination violation list.</param>
    public static void CheckRedundantPrivate(ParsedCsFile file, List<AuditViolation> violations)
    {
        foreach (MemberDeclarationSyntax member in file.Root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (member.Parent is not TypeDeclarationSyntax parentType || parentType is InterfaceDeclarationSyntax) continue;
            SyntaxTokenList modifiers = member.Modifiers;
            // C# requires an explicit accessibility modifier on non-void partial methods (CS8796).
            if (member is MethodDeclarationSyntax method &&
                modifiers.Any(SyntaxKind.PartialKeyword) &&
                method.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword })
            {
                continue;
            }

            if (modifiers.Any(SyntaxKind.PrivateKeyword) && !modifiers.Any(SyntaxKind.ProtectedKeyword))
            {
                violations.Add(new AuditViolation("NO-REDUNDANT-PRIVATE", file.RelativePath, RoslynCodeAuditor.GetLine(member),
                    "Omit redundant 'private' modifier on members whose default accessibility is already private."));
            }
        }
    }

    /// <summary>Ensures every <c>const</c> field inside a type appears before non-const fields, properties, events, or methods.</summary>
    /// <param name="file">Parsed C# source file.</param>
    /// <param name="violations">Destination violation list.</param>
    public static void CheckConstAtTop(ParsedCsFile file, List<AuditViolation> violations)
    {
        foreach (TypeDeclarationSyntax typeDecl in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            bool seenNonConstMember = false;
            foreach (MemberDeclarationSyntax member in typeDecl.Members)
            {
                if (member is FieldDeclarationSyntax field && field.Modifiers.Any(SyntaxKind.ConstKeyword))
                {
                    if (seenNonConstMember)
                    {
                        violations.Add(new AuditViolation("CONST-AT-TOP", file.RelativePath, RoslynCodeAuditor.GetLine(field),
                            $"Constant field in '{typeDecl.Identifier.Text}' must be declared above non-const members."));
                    }

                    continue;
                }

                if (member is FieldDeclarationSyntax or PropertyDeclarationSyntax or EventDeclarationSyntax or
                    EventFieldDeclarationSyntax or IndexerDeclarationSyntax or ConstructorDeclarationSyntax or MethodDeclarationSyntax)
                {
                    seenNonConstMember = true;
                }
            }
        }
    }

    /// <summary>Flags <c>if (IsLogEnabled)</c> statements whose entire body is a <c>Log(...)</c> or <c>LogSafely(...)</c> call.</summary>
    /// <param name="file">Parsed C# source file.</param>
    /// <param name="violations">Destination violation list.</param>
    public static void CheckRedundantIsLogEnabledIf(ParsedCsFile file, List<AuditViolation> violations)
    {
        foreach (IfStatementSyntax ifStmt in file.Root.DescendantNodes().OfType<IfStatementSyntax>())
        {
            if (ifStmt.Else is not null) continue;
            if (ifStmt.Condition is not IdentifierNameSyntax { Identifier.Text: "IsLogEnabled" }) continue;

            StatementSyntax body = ifStmt.Statement is BlockSyntax { Statements.Count: 1 } block
                ? block.Statements[0]
                : ifStmt.Statement;
            if (body is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation } &&
                IsLoggerCallWithIsRun(invocation))
            {
                violations.Add(new AuditViolation("NO-REDUNDANT-ISLOGENABLED-IF", file.RelativePath, RoslynCodeAuditor.GetLine(ifStmt),
                    "Remove redundant 'if (IsLogEnabled)' guard around a Log call that already receives isRun."));
            }
        }
    }

    /// <summary>Flags every C# null-forgiving (<c>!</c>) operator expression so nullable values are handled explicitly.</summary>
    /// <param name="file">Parsed C# source file.</param>
    /// <param name="violations">Destination violation list.</param>
    public static void CheckNoNullForgiving(ParsedCsFile file, List<AuditViolation> violations)
    {
        foreach (PostfixUnaryExpressionSyntax node in file.Root.DescendantNodes().OfType<PostfixUnaryExpressionSyntax>())
        {
            if (node.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                violations.Add(new AuditViolation("NO-NULL-FORGIVING", file.RelativePath, RoslynCodeAuditor.GetLine(node),
                    "Null-forgiving operator '!' is forbidden; validate for null explicitly."));
            }
        }
    }

    /// <summary>Flags non-capturing lambdas and non-instance-using helper methods that are missing <c>static</c>.</summary>
    /// <param name="file">Parsed C# source file.</param>
    /// <param name="violations">Destination violation list.</param>
    public static void CheckStaticLambdasAndMethods(ParsedCsFile file, List<AuditViolation> violations)
    {
        bool isRazorCodeBehind = file.RelativePath.EndsWith(".razor.cs", StringComparison.OrdinalIgnoreCase);

        foreach (TypeDeclarationSyntax typeDecl in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (typeDecl is InterfaceDeclarationSyntax) continue;
            HashSet<string> instanceMembers = CollectInstanceMemberNames(typeDecl);

            foreach (AnonymousFunctionExpressionSyntax lambda in typeDecl.DescendantNodes()
                .OfType<AnonymousFunctionExpressionSyntax>()
                .Where(node => ReferenceEquals(node.FirstAncestorOrSelf<TypeDeclarationSyntax>(), typeDecl)))
            {
                if (lambda.Modifiers.Any(SyntaxKind.StaticKeyword)) continue;
                if (isRazorCodeBehind) continue;
                if (!DoesLambdaCapture(lambda, instanceMembers))
                {
                    violations.Add(new AuditViolation("STATIC-LAMBDA-AND-METHOD", file.RelativePath, RoslynCodeAuditor.GetLine(lambda),
                        "Non-capturing lambda or anonymous method must be marked 'static'."));
                }
            }

            if (isRazorCodeBehind || typeDecl.BaseList is not null) continue;
            foreach (MethodDeclarationSyntax method in typeDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                if (ShouldBeStaticMethod(method, instanceMembers))
                {
                    violations.Add(new AuditViolation("STATIC-LAMBDA-AND-METHOD", file.RelativePath, RoslynCodeAuditor.GetLine(method),
                        $"Helper method '{method.Identifier.Text}' accesses no instance state and must be marked 'static'."));
                }
            }
        }
    }

    static bool IsLoggerCallWithIsRun(InvocationExpressionSyntax invocation)
    {
        string name = invocation.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
            _ => string.Empty
        };
        if (name is not ("Log" or "LogSafely")) return false;
        return invocation.ArgumentList.Arguments.Any(static arg => arg.NameColon?.Name.Identifier.Text == "isRun");
    }

    static HashSet<string> CollectInstanceMemberNames(TypeDeclarationSyntax typeDecl)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (MemberDeclarationSyntax member in typeDecl.Members)
        {
            if (member.Modifiers.Any(SyntaxKind.StaticKeyword) || member.Modifiers.Any(SyntaxKind.ConstKeyword)) continue;
            switch (member)
            {
                case FieldDeclarationSyntax field:
                    foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables) names.Add(variable.Identifier.Text);
                    break;
                case PropertyDeclarationSyntax property:
                    names.Add(property.Identifier.Text);
                    break;
                case MethodDeclarationSyntax method:
                    names.Add(method.Identifier.Text);
                    break;
                case EventFieldDeclarationSyntax eventField:
                    foreach (VariableDeclaratorSyntax variable in eventField.Declaration.Variables) names.Add(variable.Identifier.Text);
                    break;
                case EventDeclarationSyntax eventDecl:
                    names.Add(eventDecl.Identifier.Text);
                    break;
            }
        }

        return names;
    }

    static bool DoesLambdaCapture(AnonymousFunctionExpressionSyntax lambda, HashSet<string> instanceMembers)
    {
        SyntaxNode body = lambda.Body;
        if (body.DescendantNodesAndSelf().Any(static n => n is ThisExpressionSyntax or BaseExpressionSyntax)) return true;

        HashSet<string> localNames = CollectLocalNames(lambda);
        HashSet<string> outerNames = CollectOuterScopeNames(lambda);
        bool inStaticContext = IsInsideStaticMember(lambda);

        foreach (IdentifierNameSyntax id in body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (IsNonValueIdentifier(id)) continue;
            string name = id.Identifier.Text;
            if (localNames.Contains(name)) continue;
            if (outerNames.Contains(name)) return true;
            if (!inStaticContext && instanceMembers.Contains(name)) return true;
        }

        return false;
    }

    static bool ShouldBeStaticMethod(MethodDeclarationSyntax method, HashSet<string> instanceMembers)
    {
        SyntaxTokenList mods = method.Modifiers;
        if (mods.Any(SyntaxKind.StaticKeyword) || mods.Any(SyntaxKind.OverrideKeyword) ||
            mods.Any(SyntaxKind.VirtualKeyword) || mods.Any(SyntaxKind.AbstractKeyword) ||
            mods.Any(SyntaxKind.PartialKeyword) || mods.Any(SyntaxKind.ExternKeyword) ||
            mods.Any(SyntaxKind.PublicKeyword) || mods.Any(SyntaxKind.ProtectedKeyword))
        {
            return false;
        }

        if (method.ExplicitInterfaceSpecifier is not null || IsEventHandlerSignature(method)) return false;
        SyntaxNode? body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is null) return false;
        if (body.DescendantNodesAndSelf().Any(static n => n is ThisExpressionSyntax or BaseExpressionSyntax)) return false;

        HashSet<string> localNames = CollectLocalNames(method);
        foreach (IdentifierNameSyntax id in body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (IsNonValueIdentifier(id)) continue;
            string name = id.Identifier.Text;
            if (!localNames.Contains(name) && instanceMembers.Contains(name)) return false;
        }

        return true;
    }

    static bool IsEventHandlerSignature(MethodDeclarationSyntax method)
    {
        SeparatedSyntaxList<ParameterSyntax> parameters = method.ParameterList.Parameters;
        if (parameters.Count != 2) return false;
        string secondType = parameters[1].Type?.ToString() ?? string.Empty;
        return secondType.EndsWith("EventArgs", StringComparison.Ordinal);
    }

    static bool IsInsideStaticMember(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (ancestor is MemberDeclarationSyntax member && ancestor is not TypeDeclarationSyntax)
            {
                return member.Modifiers.Any(SyntaxKind.StaticKeyword);
            }
        }

        return false;
    }

    static HashSet<string> CollectOuterScopeNames(AnonymousFunctionExpressionSyntax lambda)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (SyntaxNode ancestor in lambda.Ancestors())
        {
            if (ancestor is TypeDeclarationSyntax) break;
            AddDeclaredNamesFromScope(ancestor, names, includeDescendants: ancestor is BlockSyntax or SwitchSectionSyntax);
        }

        return names;
    }

    static HashSet<string> CollectLocalNames(SyntaxNode scope)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        AddDeclaredNamesFromScope(scope, names, includeDescendants: true);
        return names;
    }

    static void AddDeclaredNamesFromScope(SyntaxNode scope, HashSet<string> names, bool includeDescendants)
    {
        switch (scope)
        {
            case SimpleLambdaExpressionSyntax simple:
                names.Add(simple.Parameter.Identifier.Text);
                break;
            case ParenthesizedLambdaExpressionSyntax paren:
                foreach (ParameterSyntax p in paren.ParameterList.Parameters) names.Add(p.Identifier.Text);
                break;
            case AnonymousMethodExpressionSyntax anon when anon.ParameterList is not null:
                foreach (ParameterSyntax p in anon.ParameterList.Parameters) names.Add(p.Identifier.Text);
                break;
            case MethodDeclarationSyntax method:
                foreach (ParameterSyntax p in method.ParameterList.Parameters) names.Add(p.Identifier.Text);
                break;
            case ConstructorDeclarationSyntax ctor:
                foreach (ParameterSyntax p in ctor.ParameterList.Parameters) names.Add(p.Identifier.Text);
                break;
            case LocalFunctionStatementSyntax localFn:
                names.Add(localFn.Identifier.Text);
                foreach (ParameterSyntax p in localFn.ParameterList.Parameters) names.Add(p.Identifier.Text);
                break;
        }

        if (!includeDescendants) return;
        foreach (SyntaxNode node in scope.DescendantNodes())
        {
            switch (node)
            {
                case VariableDeclaratorSyntax v:
                    names.Add(v.Identifier.Text);
                    break;
                case SingleVariableDesignationSyntax d:
                    names.Add(d.Identifier.Text);
                    break;
                case ForEachStatementSyntax fe:
                    names.Add(fe.Identifier.Text);
                    break;
                case CatchDeclarationSyntax cd when cd.Identifier.ValueText.Length > 0:
                    names.Add(cd.Identifier.Text);
                    break;
                case LocalFunctionStatementSyntax lf:
                    names.Add(lf.Identifier.Text);
                    break;
                case ParameterSyntax p:
                    names.Add(p.Identifier.Text);
                    break;
            }
        }
    }

    static bool IsNonValueIdentifier(IdentifierNameSyntax id)
    {
        SyntaxNode? parent = id.Parent;
        return parent switch
        {
            MemberAccessExpressionSyntax access when ReferenceEquals(access.Name, id) => true,
            NameColonSyntax colon when ReferenceEquals(colon.Name, id) => true,
            NameEqualsSyntax equals when ReferenceEquals(equals.Name, id) => true,
            QualifiedNameSyntax or AliasQualifiedNameSyntax or AttributeSyntax or TypeArgumentListSyntax => true,
            VariableDeclarationSyntax or ParameterSyntax or CastExpressionSyntax or TypeOfExpressionSyntax => true,
            ObjectCreationExpressionSyntax or ArrayTypeSyntax or NullableTypeSyntax or BaseTypeSyntax => true,
            CatchDeclarationSyntax or UsingDirectiveSyntax or NamespaceDeclarationSyntax => true,
            _ => false
        };
    }
}
