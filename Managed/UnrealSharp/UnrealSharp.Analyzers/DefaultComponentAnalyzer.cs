using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using UnrealSharp.SourceGenerator.Utilities;

namespace UnrealSharp.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class DefaultComponentAnalyzer : DiagnosticAnalyzer
{
    private const string RootComponentArgument = "RootComponent";
    private const string NativeClassPtrFieldName = "NativeClassPtr";
    private const ulong ClassFlagsAbstract = 0x00000001UL;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(
        DefaultComponentRule,
        DefaultComponentSetterRule,
        DefaultComponentRootOverrideRule
        );
    
    public const string DefaultComponentAnalyzerId = "US0013";
    private static readonly LocalizableString DefaultComponentAnalyzerTitle = "UnrealSharp DefaultComponent Analyzer";
    private static readonly LocalizableString DefaultComponentAnalyzerMessageFormat = "{0} is a DefaultComponent, which is not inherit from UActorComponent";
    private static readonly LocalizableString DefaultComponentAnalyzerDescription = "Ensures property type marked as DefaultComponent inherits from UActorComponent.";
    private static readonly DiagnosticDescriptor DefaultComponentRule = new(DefaultComponentAnalyzerId, DefaultComponentAnalyzerTitle, DefaultComponentAnalyzerMessageFormat, RuleCategory.Category, DiagnosticSeverity.Error, isEnabledByDefault: true, description: DefaultComponentAnalyzerDescription);

    public const string DefaultComponentSetterAnalyzerId = "US0014";
    private static readonly LocalizableString DefaultComponentSetterAnalyzerTitle = "UnrealSharp DefaultComponent Setter Analyzer";
    private static readonly LocalizableString DefaultComponentSetterAnalyzerMessageFormat = "{0} is a DefaultComponent without setter";
    private static readonly LocalizableString DefaultComponentSetterAnalyzerDescription = "Ensures property marked as DefaultComponent has setter.";
    private static readonly DiagnosticDescriptor DefaultComponentSetterRule = new(DefaultComponentSetterAnalyzerId, DefaultComponentSetterAnalyzerTitle, DefaultComponentSetterAnalyzerMessageFormat, RuleCategory.Category, DiagnosticSeverity.Error, isEnabledByDefault: true, description: DefaultComponentSetterAnalyzerDescription);

    public const string DefaultComponentRootOverrideAnalyzerId = "US0015";
    private static readonly LocalizableString DefaultComponentRootOverrideAnalyzerTitle = "UnrealSharp RootComponent Override Analyzer";
    private static readonly LocalizableString DefaultComponentRootOverrideAnalyzerMessageFormat = "Property '{0}' specifies RootComponent = true, but managed Actor base class '{1}' already owns an SCS root component. Mark '{1}' with [UClass(ClassFlags.Abstract)] (without USceneComponent default components) or remove RootComponent = true.";
    private static readonly LocalizableString DefaultComponentRootOverrideAnalyzerDescription = "Ensures derived managed Actor classes do not declare RootComponent = true when a managed Actor base class already owns an SCS root component.";
    private static readonly DiagnosticDescriptor DefaultComponentRootOverrideRule = new(DefaultComponentRootOverrideAnalyzerId, DefaultComponentRootOverrideAnalyzerTitle, DefaultComponentRootOverrideAnalyzerMessageFormat, RuleCategory.Category, DiagnosticSeverity.Error, isEnabledByDefault: true, description: DefaultComponentRootOverrideAnalyzerDescription);
    
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterSymbolAction(AnalyzeClassProperties, SymbolKind.Property);
    }

    private static void AnalyzeClassProperties(SymbolAnalysisContext context)
    {
        if (context.Symbol.ContainingType.TypeKind != TypeKind.Class)
        {
            return;
        }
        
        if (context.Symbol is not IPropertySymbol propertySymbol)
        {
            return;
        }

        if (propertySymbol.PartialDefinitionPart is not null)
        {
            return;
        }
        
        if (!AnalyzerStatics.TryGetAttribute(propertySymbol, AnalyzerStatics.UPropertyAttribute, out var propertyAttribute))
        {
            return;
        }

        bool isDefaultComponent = AnalyzerStatics.IsDefaultComponent(propertyAttribute);
        bool inheritFromActorComponent = AnalyzerStatics.InheritsFrom(propertySymbol, AnalyzerStatics.UActorComponent);
        
        if (isDefaultComponent && !inheritFromActorComponent)
        {
            context.ReportDiagnostic(Diagnostic.Create(DefaultComponentRule, propertySymbol.Locations[0], propertySymbol.Name));
        }

        if (isDefaultComponent && propertySymbol.SetMethod is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(DefaultComponentSetterRule, propertySymbol.Locations[0], propertySymbol.Name));
        }

        if (isDefaultComponent &&
            IsRootComponent(propertyAttribute) &&
            AnalyzerStatics.InheritsFrom(propertySymbol.ContainingType, AnalyzerStatics.AActor))
        {
            INamedTypeSymbol? baseType = propertySymbol.ContainingType.BaseType;
            while (baseType is not null && baseType.Name != AnalyzerStatics.AActor)
            {
                if (!AnalyzerStatics.TryGetAttribute(baseType, AnalyzerStatics.UClassAttribute, out var baseClassAttribute))
                {
                    baseType = baseType.BaseType;
                    continue;
                }

                if (!IsManagedUClass(baseType))
                {
                    break;
                }

                bool isAbstract = baseClassAttribute is not null && HasAbstractClassFlag(baseClassAttribute);
                if (!isAbstract || HasDefaultSceneComponent(baseType))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DefaultComponentRootOverrideRule,
                        propertySymbol.Locations[0],
                        propertySymbol.Name,
                        baseType.Name));
                    break;
                }

                baseType = baseType.BaseType;
            }
        }
    }

    private static bool IsRootComponent(AttributeData? attributeData)
    {
        if (attributeData?.AttributeClass?.Name != AnalyzerStatics.UPropertyAttribute)
        {
            return false;
        }

        var argument = attributeData.NamedArguments.FirstOrDefault(x => x.Key == RootComponentArgument);
        if (string.IsNullOrWhiteSpace(argument.Key))
        {
            return false;
        }

        return argument.Value.Value is true;
    }

    private static bool IsManagedUClass(INamedTypeSymbol typeSymbol)
    {
        if (typeSymbol.Locations.Any(location => location.IsInSource))
        {
            foreach (ISymbol member in typeSymbol.GetMembers(NativeClassPtrFieldName))
            {
                if (member is IFieldSymbol { IsStatic: true })
                {
                    return false;
                }
            }

            return true;
        }

        string fullName = typeSymbol.ContainingNamespace.IsGlobalNamespace
            ? typeSymbol.Name
            : $"{typeSymbol.ContainingNamespace.ToDisplayString()}.{typeSymbol.Name}";
        string safeName = MakeIdentifier(fullName);
        string registrarMetadataName = typeSymbol.ContainingNamespace.IsGlobalNamespace
            ? $"{safeName}_Registration"
            : $"{typeSymbol.ContainingNamespace.ToDisplayString()}.{safeName}_Registration";

        return typeSymbol.ContainingAssembly.GetTypeByMetadataName(registrarMetadataName) is not null;
    }

    private static string MakeIdentifier(string fullName)
    {
        var chars = new char[fullName.Length];
        for (int i = 0; i < fullName.Length; i++)
        {
            chars[i] = char.IsLetterOrDigit(fullName[i]) ? fullName[i] : '_';
        }

        return new string(chars);
    }

    private static bool HasAbstractClassFlag(AttributeData uclassAttribute)
    {
        if (uclassAttribute.ConstructorArguments.Length > 0 &&
            TryReadUInt64(uclassAttribute.ConstructorArguments[0].Value, out ulong ctorFlags) &&
            (ctorFlags & ClassFlagsAbstract) != 0)
        {
            return true;
        }

        foreach (var namedArg in uclassAttribute.NamedArguments)
        {
            if (namedArg.Key == "Flags" &&
                TryReadUInt64(namedArg.Value.Value, out ulong namedFlags) &&
                (namedFlags & ClassFlagsAbstract) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadUInt64(object? value, out ulong result)
    {
        switch (value)
        {
            case ulong u64:
                result = u64;
                return true;
            case long i64:
                result = unchecked((ulong)i64);
                return true;
            case uint u32:
                result = u32;
                return true;
            case int i32:
                result = unchecked((ulong)i32);
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static bool HasDefaultSceneComponent(INamedTypeSymbol typeSymbol)
    {
        foreach (ISymbol member in typeSymbol.GetMembers())
        {
            if (member is not IPropertySymbol prop)
            {
                continue;
            }

            if (!AnalyzerStatics.TryGetAttribute(prop, AnalyzerStatics.UPropertyAttribute, out var propAttr))
            {
                continue;
            }

            if (AnalyzerStatics.IsDefaultComponent(propAttr) &&
                AnalyzerStatics.InheritsFrom(prop, AnalyzerStatics.USceneComponent))
            {
                return true;
            }
        }

        return false;
    }
}