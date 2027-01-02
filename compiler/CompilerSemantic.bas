' Static checks for the linked and specialized program.
Module CompilerSemantic
    Import CompilerSyntax
    Import CompilerLibrary
    Import CompilerApi
    Import CompilerNative
    Import CompilerGeneric

    Function IsNumeric(valueType As String) As Boolean
        Return valueType = "Integer" Or valueType = "Double"
    End Function

    Function IsScalar(valueType As String) As Boolean
        Return IsNumeric(valueType) Or valueType = "Boolean" Or valueType = "String" Or valueType = "String?" Or valueType = "Integer?"
    End Function

    Function IsArrayType(name As String) As Boolean
        Return Right(name, 2) = "[]"
    End Function

    Function TypeDefinition(name As String) As String
        Dim opening = InStr(UCase(name), "(OF ")
        If opening = 0 Then
            Return name
        End If
        Return Left(name, opening - 1)
    End Function

    Function TypeArguments(name As String) As String[]
        Dim arguments = New List(Of String)()
        Dim opening = InStr(UCase(name), "(OF ")
        If opening = 0 Or Right(name, 1) <> ")" Then
            Return arguments.ToArray()
        End If
        Dim start = opening + 4
        Dim depth = 0
        For index As Integer = start To Len(name) - 1
            Dim character = Mid(name, index, 1)
            If character = "(" Then
                depth = depth + 1
            ElseIf character = ")" Then
                depth = depth - 1
            ElseIf character = "," And depth = 0 Then
                arguments.Add(Trim(Mid(name, start, index - start)))
                start = index + 1
            End If
        Next index
        arguments.Add(Trim(Mid(name, start, Len(name) - start)))
        Return arguments.ToArray()
    End Function

    Function FormatType(definition As String, arguments As String[]) As String
        Return definition & "(Of " & Join(arguments, ",") & ")"
    End Function

    ' The type arguments of a specialised class can name another module.
    Function ModulePrefix(name As String) As String
        Dim separator = InStrAny(name, ".(", 1)
        If separator = 0 Or Mid(name, separator, 1) = "(" Then
            Return ""
        End If
        Return Left(name, separator)
    End Function

    ' Whether an Exit or Continue can reach an enclosing loop. Finally must complete, so it hides outer loops.
    Enum LoopReach
        None
        Open
        Closed
    End Enum

    Class Scope
        Private ParentScope As Scope
        Private Variables As Dictionary(Of String, String)
        Private ReadOnlyNames As Dictionary(Of String, Boolean)
        Public InCatch As Boolean
        Public InFinally As Boolean
        Public ForLoop As LoopReach
        Public WhileLoop As LoopReach

        Public Sub New(parent As Scope)
            Me.ParentScope = parent
            If parent <> Nothing Then
                Me.InCatch = parent.InCatch
                Me.InFinally = parent.InFinally
                Me.ForLoop = parent.ForLoop
                Me.WhileLoop = parent.WhileLoop
            End If
        End Sub

        Public Sub EnterFinally()
            Me.InFinally = True
            If Me.ForLoop = LoopReach.Open Then
                Me.ForLoop = LoopReach.Closed
            End If
            If Me.WhileLoop = LoopReach.Open Then
                Me.WhileLoop = LoopReach.Closed
            End If
        End Sub

        Public Sub Declare(name As String, valueType As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables = Nothing Then
                Me.Variables = New Dictionary(Of String, String)()
            End If
            If Me.Variables.ContainsKey(key) Then
                CompilerSyntax.Fail(span, "Variable '" & name & "' is already declared in this scope.")
            End If
            Me.Variables.Add(key, valueType)
        End Sub

        Public Sub DeclareReadOnly(name As String, valueType As String, span As CompilerSyntax.SourceLocation)
            Me.Declare(name, valueType, span)
            If Me.ReadOnlyNames = Nothing Then
                Me.ReadOnlyNames = New Dictionary(Of String, Boolean)()
            End If
            Me.ReadOnlyNames.Add(CompilerSyntax.NameKey(name), True)
        End Sub

        Public Function Exists(name As String) As Boolean
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables <> Nothing And Me.Variables.ContainsKey(key) Then
                Return True
            End If
            If Me.ParentScope <> Nothing Then
                Return Me.ParentScope.Exists(name)
            End If
            Return False
        End Function

        Public Function IsReadOnly(name As String) As Boolean
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables <> Nothing And Me.Variables.ContainsKey(key) Then
                Return Me.ReadOnlyNames <> Nothing And Me.ReadOnlyNames.ContainsKey(key)
            End If
            If Me.ParentScope <> Nothing Then
                Return Me.ParentScope.IsReadOnly(name)
            End If
            Return False
        End Function

        Public Function Lookup(name As String, span As CompilerSyntax.SourceLocation) As String
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables <> Nothing And Me.Variables.ContainsKey(key) Then
                Return Me.Variables[key]
            End If
            If Me.ParentScope <> Nothing Then
                Return Me.ParentScope.Lookup(name, span)
            End If
            CompilerSyntax.Fail(span, "Unknown variable '" & name & "'.")
            Return ""
        End Function
    End Class

    Class ResolvedMember
        Public OwnerName As String
        Public Declaration As CompilerSyntax.ClassMember

        Public Sub New(ownerName As String, declaration As CompilerSyntax.ClassMember)
            Me.OwnerName = ownerName
            Me.Declaration = declaration
        End Sub
    End Class

    Function MemberName(member As CompilerSyntax.ClassMember) As String
        If member.Field <> Nothing Then
            Return member.Field.Name
        End If
        If member.PropertyMember <> Nothing Then
            Return member.PropertyMember.Name
        End If
        Return member.Method.Name
    End Function

    Function MemberSpan(member As CompilerSyntax.ClassMember) As CompilerSyntax.SourceLocation
        If member.Field <> Nothing Then
            Return member.Field.Span
        End If
        If member.PropertyMember <> Nothing Then
            Return member.PropertyMember.Span
        End If
        Return member.Method.Span
    End Function

    Function MemberAccess(member As CompilerSyntax.ClassMember) As Integer
        If member.Field <> Nothing Then
            Return member.Field.Access
        End If
        If member.PropertyMember <> Nothing Then
            Return member.PropertyMember.Access
        End If
        Return member.Method.Access
    End Function

    Function MemberVirtualKind(member As CompilerSyntax.ClassMember) As Integer
        If member.Field <> Nothing Then
            Return member.Field.VirtualKind
        End If
        If member.PropertyMember <> Nothing Then
            Return member.PropertyMember.VirtualKind
        End If
        Return member.Method.VirtualKind
    End Function

    Class Checker
        Private Routines As Dictionary(Of String, CompilerSyntax.Routine)
        Private Classes As Dictionary(Of String, CompilerSyntax.ClassDeclaration)
        Private Enums As Dictionary(Of String, CompilerSyntax.EnumDeclaration)
        Private Interfaces As Dictionary(Of String, CompilerSyntax.InterfaceDeclaration)
        Private Records As Dictionary(Of String, CompilerSyntax.RecordDeclaration)
        Private InterfaceMembers As Dictionary(Of String, Dictionary(Of String, CompilerSyntax.ClassMember))
        Private InterfaceAncestors As Dictionary(Of String, List(Of String))
        Private PrimitiveTypes As Dictionary(Of String, String)
        Private ResolvedTypes As Dictionary(Of String, String)
        Private ClassMembers As Dictionary(Of String, Dictionary(Of String, ResolvedMember))
        Private ParsedTypeArguments As Dictionary(Of String, String[])
        Private ParsedCollectionSignatures As Dictionary(Of String, String[])
        Private CurrentClass As String
        Private CurrentModulePrefix As String
        Private GenericContext As CompilerGeneric.Context
        ' Each signature contains a result type followed by its argument types.
        ' Number and Scalar describe the polymorphic standard-library signatures.
        Private Builtins As CompilerLibrary.Catalog

        Public Sub SetGenericContext(context As CompilerGeneric.Context)
            Me.GenericContext = context
        End Sub

        Public Sub New()
            Me.Routines = New Dictionary(Of String, CompilerSyntax.Routine)()
            Me.Classes = New Dictionary(Of String, CompilerSyntax.ClassDeclaration)()
            Me.Enums = New Dictionary(Of String, CompilerSyntax.EnumDeclaration)()
            Me.Interfaces = New Dictionary(Of String, CompilerSyntax.InterfaceDeclaration)()
            Me.Records = New Dictionary(Of String, CompilerSyntax.RecordDeclaration)()
            Me.InterfaceMembers = New Dictionary(Of String, Dictionary(Of String, CompilerSyntax.ClassMember))()
            Me.InterfaceAncestors = New Dictionary(Of String, List(Of String))()
            Me.PrimitiveTypes = New Dictionary(Of String, String)()
            Me.ResolvedTypes = New Dictionary(Of String, String)()
            Me.ClassMembers = New Dictionary(Of String, Dictionary(Of String, ResolvedMember))()
            Me.ParsedTypeArguments = New Dictionary(Of String, String[])()
            Me.ParsedCollectionSignatures = New Dictionary(Of String, String[])()
            For Each primitive In Split("Integer|Integer?|Double|Decimal|Decimal?|Boolean|String|String?|DateTime|Duration|CsvTable|DataSnapshot|DataCursor|JsonValue|Exception|HttpResponse|ProgramResult|RegexMatchResult|BinaryData|MCPServer|MCPTool|MCPPrompt|MCPResource|InferenceConversation|InferenceStream|MapView|MapLayer|UIWindow|UIElement|UIEvent|UICanvas|Database|DBQuery|DBValue|DBExpr|DBColumn|DBTable|DBMigration|DBWindow", "|")
                Me.PrimitiveTypes.Add(CompilerSyntax.NameKey(primitive), primitive)
                Me.ResolvedTypes.Add(primitive, primitive)
            Next primitive
            Me.Builtins = New CompilerLibrary.Catalog()
        End Sub

        Public Function HasBuiltin(name As String) As Boolean
            Return Me.Builtins.HasRoutine(name)
        End Function

        Public Function CanonicalType(name As String, span As CompilerSyntax.SourceLocation) As String
            If Me.ResolvedTypes.ContainsKey(name) Then
                Return Me.ResolvedTypes[name]
            End If
            Dim resolved = Me.ResolveType(name, span)
            Me.ResolvedTypes.Add(name, resolved)
            Return resolved
        End Function

        Private Function ResolveType(name As String, span As CompilerSyntax.SourceLocation) As String
            If IsArrayType(name) Then
                Dim element = Left(name, Len(name) - 2)
                If IsArrayType(element) Then
                    CompilerSyntax.Fail(span, "Only one-dimensional arrays are supported.")
                End If
                Return Me.CanonicalType(element, span) & "[]"
            End If
            Dim key = CompilerSyntax.NameKey(name)
            If Me.PrimitiveTypes.ContainsKey(key) Then
                Return Me.PrimitiveTypes[key]
            End If
            If Me.Classes.ContainsKey(key) Then
                Return Me.Classes[key].Name
            End If
            If Me.Enums.ContainsKey(key) Then
                Return Me.Enums[key].Name
            End If
            If Me.Interfaces.ContainsKey(key) Then
                Return Me.Interfaces[key].Name
            End If
            If Me.Records.ContainsKey(key) Then
                Return Me.Records[key].Name
            End If
            Dim definition = CompilerSyntax.NameKey(TypeDefinition(name))
            If definition = "LIST" Or definition = "DICTIONARY" Or definition = "KEYVALUEPAIR" Then
                Dim arguments = TypeArguments(name)
                Dim count = 2
                Dim canonicalName = "Dictionary"
                If definition = "KEYVALUEPAIR" Then
                    canonicalName = "KeyValuePair"
                End If
                If definition = "LIST" Then
                    count = 1
                    canonicalName = "List"
                End If
                If Len(arguments) <> count Then
                    CompilerSyntax.Fail(span, "'" & canonicalName & "' requires " & ToStr(count) & " type argument(s).")
                End If
                For index As Integer = 0 To Len(arguments) - 1
                    arguments[index] = Me.CanonicalType(arguments[index], span)
                Next index
                If definition = "DICTIONARY" Then
                    Dim keyType = arguments[0]
                    If keyType <> "Integer" And keyType <> "Double" And keyType <> "Boolean" And keyType <> "String" And keyType <> "DateTime" And keyType <> "Duration" And Not Me.Enums.ContainsKey(CompilerSyntax.NameKey(keyType)) Then
                        CompilerSyntax.Fail(span, "Invalid Dictionary key type '" & keyType & "'.")
                    End If
                End If
                Return FormatType(canonicalName, arguments)
            End If
            CompilerSyntax.Fail(span, "Unsupported or unknown type '" & name & "'.")
            Return ""
        End Function

        ' Checked collection types have canonical, immutable argument names.
        ' The type resolver uses its own array when it needs to rewrite arguments.
        Private Function CheckedTypeArguments(name As String) As String[]
            If Not Me.ParsedTypeArguments.ContainsKey(name) Then
                Me.ParsedTypeArguments.Add(name, TypeArguments(name))
            End If
            Return Me.ParsedTypeArguments[name]
        End Function

        Public Function IsAssignable(expected As String, actual As String) As Boolean
            If expected = actual Or (expected = "Double" And actual = "Integer") Or (expected = "Integer?" And actual = "Integer") Or (expected = "String?" And actual = "String") Then
                Return True
            End If
            If expected = "Decimal" Or expected = "Decimal?" Then
                Return actual = "Integer" Or (expected = "Decimal?" And (actual = "Decimal" Or actual = "Nothing"))
            End If
            If actual = "Nothing" Then
                Dim definition = TypeDefinition(expected)
                Dim nativeReferences = "|CsvTable|DataSnapshot|DataCursor|JsonValue|Exception|HttpResponse|ProgramResult|RegexMatchResult|BinaryData|Integer?|String?|MCPServer|MCPTool|MCPPrompt|MCPResource|InferenceConversation|InferenceStream|MapView|MapLayer|UIWindow|UIElement|UIEvent|UICanvas|Database|DBQuery|DBValue|DBExpr|DBColumn|DBTable|DBMigration|DBWindow|"
                Return Me.Classes.ContainsKey(CompilerSyntax.NameKey(expected)) Or Me.Interfaces.ContainsKey(CompilerSyntax.NameKey(expected)) Or IsArrayType(expected) Or InStr(nativeReferences, "|" & expected & "|") > 0 Or definition = "List" Or definition = "Dictionary" Or definition = "KeyValuePair"
            End If
            Dim actualKey = CompilerSyntax.NameKey(actual)
            Dim expectedKey = CompilerSyntax.NameKey(expected)
            If Me.Interfaces.ContainsKey(actualKey) Then
                Return Me.InterfaceAncestors[actualKey].Contains(expectedKey)
            End If
            If Me.Classes.ContainsKey(actualKey) Then
                If Me.Classes.ContainsKey(expectedKey) Then
                    Return Me.IsSameOrDerived(actual, expected)
                End If
                If Me.Interfaces.ContainsKey(expectedKey) Then
                    Return Me.ImplementsInterface(actual, expected)
                End If
            End If
            Return False
        End Function

        Private Sub ValidateGenericConstraints()
            If Me.GenericContext = Nothing Then
                Return
            End If
            For Each check In Me.GenericContext.Constraints
                Dim actual = Me.CanonicalType(check.Argument, check.Span)
                Dim actualKey = CompilerSyntax.NameKey(actual)
                Dim definition = TypeDefinition(actual)
                For Each requirement In check.Requirements
                    Dim marker = CompilerSyntax.NameKey(requirement)
                    Dim satisfied = False
                    If marker = "CLASS" Then
                            satisfied = Me.IsAssignable(actual, "Nothing") And Right(actual, 1) <> "?"
                    ElseIf marker = "STRUCTURE" Then
                        satisfied = InStr("|Integer|Double|Decimal|Boolean|String|DateTime|Duration|", "|" & actual & "|") > 0 Or Me.Records.ContainsKey(actualKey) Or Me.Enums.ContainsKey(actualKey)
                    Else
                        If marker = "NEW" Then
                        satisfied = Me.Records.ContainsKey(actualKey) Or definition = "List" Or definition = "Dictionary"
                        If Me.Classes.ContainsKey(actualKey) Then
                            Dim owner = Me.Classes[actualKey]
                            If Not owner.IsAbstract Then
                                Dim constructor = Me.FindMember(owner, "New")
                                satisfied = constructor = Nothing Or (constructor.Method <> Nothing And constructor.Method.Access = 0 And constructor.Method.Parameters.Count = 0)
                            End If
                        End If
                        Else
                        Dim expected = Me.CanonicalType(requirement, check.Span)
                        satisfied = expected = actual
                        If Me.Classes.ContainsKey(actualKey) Then
                            If Me.Classes.ContainsKey(CompilerSyntax.NameKey(expected)) Then
                                satisfied = Me.IsSameOrDerived(actual, expected)
                            End If
                            If Me.Interfaces.ContainsKey(CompilerSyntax.NameKey(expected)) Then
                                satisfied = Me.ImplementsInterface(actual, expected)
                            End If
                        End If
                        If Me.Interfaces.ContainsKey(actualKey) Then
                            satisfied = satisfied Or Me.InterfaceAncestors[actualKey].Contains(CompilerSyntax.NameKey(expected))
                        End If
                        End If
                    End If
                    If Not satisfied Then
                        CompilerSyntax.Fail(check.Span, "Type argument '" & actual & "' does not satisfy constraint '" & requirement & "'.")
                    End If
                Next requirement
            Next check
        End Sub

        Private Sub RequireAssignable(expected As String, actual As String, span As CompilerSyntax.SourceLocation, subject As String)
            If Not Me.IsAssignable(expected, actual) Then
                CompilerSyntax.Fail(span, subject & " expects " & expected & ", but received " & actual & "." & CompilerLibrary.ValueOrAdvice(expected, actual))
            End If
        End Sub

        Private Function RoutineType(routine As CompilerSyntax.Routine) As String
            If routine.ReturnType = "" Then
                Return "Void"
            End If
            Return Me.CanonicalType(routine.ReturnType, routine.Span)
        End Function

        Private Function FindMember(owner As CompilerSyntax.ClassDeclaration, name As String) As CompilerSyntax.ClassMember
            Dim resolved = Me.FindOwnMember(owner, CompilerSyntax.NameKey(name))
            If resolved <> Nothing Then
                Return resolved.Declaration
            End If
            Return Nothing
        End Function

        Private Function FindOwnMember(owner As CompilerSyntax.ClassDeclaration, key As String) As ResolvedMember
            ' A Checker sees one fixed set of declarations. A pending generic
            ' specialization starts a new checker with fresh indices.
            If Not Me.ClassMembers.ContainsKey(owner.Name) Then
                Dim index = New Dictionary(Of String, ResolvedMember)()
                For Each member In owner.Members
                    Dim memberKey = CompilerSyntax.NameKey(MemberName(member))
                    If Not index.ContainsKey(memberKey) Then
                        index.Add(memberKey, New ResolvedMember(owner.Name, member))
                    End If
                Next member
                Me.ClassMembers.Add(owner.Name, index)
            End If
            Dim members = Me.ClassMembers[owner.Name]
            If members.ContainsKey(key) Then
                Return members[key]
            End If
            Return Nothing
        End Function

        Private Function BaseClass(owner As CompilerSyntax.ClassDeclaration) As CompilerSyntax.ClassDeclaration
            If owner.BaseTypeName = "" Then
                Return Nothing
            End If
            Dim key = CompilerSyntax.NameKey(owner.BaseTypeName)
            If Not Me.Classes.ContainsKey(key) Then
                CompilerSyntax.Fail(owner.Span, "Unknown base class '" & owner.BaseTypeName & "'.")
            End If
            Return Me.Classes[key]
        End Function

        Public Function IsSameOrDerived(actual As String, expected As String) As Boolean
            Dim actualKey = CompilerSyntax.NameKey(actual)
            Dim expectedKey = CompilerSyntax.NameKey(expected)
            If Not Me.Classes.ContainsKey(actualKey) Then
                Return False
            End If
            Dim owner = Me.Classes[actualKey]
            Dim visited = New Dictionary(Of String, Boolean)()
            While owner <> Nothing
                Dim key = CompilerSyntax.NameKey(owner.Name)
                If key = expectedKey Then
                    Return True
                End If
                If visited.ContainsKey(key) Then
                    CompilerSyntax.Fail(owner.Span, "Inheritance cycle involving class '" & owner.Name & "'.")
                End If
                visited.Add(key, True)
                owner = Me.BaseClass(owner)
            End While
            Return False
        End Function

        Private Function ImplementsInterface(actual As String, contractName As String) As Boolean
            Dim owner = Me.Classes[CompilerSyntax.NameKey(actual)]
            Dim expected = CompilerSyntax.NameKey(contractName)
            While owner <> Nothing
                For Each implemented In owner.Interfaces
                    Dim key = CompilerSyntax.NameKey(implemented)
                    If key = expected Or Me.InterfaceAncestors[key].Contains(expected) Then
                        Return True
                    End If
                Next implemented
                owner = Me.BaseClass(owner)
            End While
            Return False
        End Function

        Private Function FindClassMember(owner As CompilerSyntax.ClassDeclaration, name As String) As ResolvedMember
            Dim key = CompilerSyntax.NameKey(name)
            While owner <> Nothing
                Dim member = Me.FindOwnMember(owner, key)
                If member <> Nothing Then
                    Return member
                End If
                owner = Me.BaseClass(owner)
            End While
            Return Nothing
        End Function

        Private Function FindRecordField(owner As CompilerSyntax.RecordDeclaration, name As String) As CompilerSyntax.FieldDeclaration
            For Each field In owner.Fields
                If CompilerSyntax.NameKey(field.Name) = CompilerSyntax.NameKey(name) Then
                    Return field
                End If
            Next field
            Return Nothing
        End Function

        Private Function ResolveReferenceMember(receiverType As String, name As String) As ResolvedMember
            Dim key = CompilerSyntax.NameKey(receiverType)
            If Me.Classes.ContainsKey(key) Then
                Return Me.FindClassMember(Me.Classes[key], name)
            End If
            If Me.Interfaces.ContainsKey(key) Then
                Dim members = Me.InterfaceMembers[key]
                Dim memberKey = CompilerSyntax.NameKey(name)
                If members.ContainsKey(memberKey) Then
                    Return New ResolvedMember(receiverType, members[memberKey])
                End If
            End If
            Return Nothing
        End Function

        Private Function MemberValueType(member As CompilerSyntax.ClassMember, span As CompilerSyntax.SourceLocation) As String
            If member.Field <> Nothing Then
                Return Me.CanonicalType(member.Field.TypeName, member.Field.Span)
            End If
            If member.PropertyMember <> Nothing Then
                Return Me.CanonicalType(member.PropertyMember.TypeName, member.PropertyMember.Span)
            End If
            CompilerSyntax.Fail(span, "Method '" & MemberName(member) & "' must be called.")
            Return ""
        End Function

        Private Sub CheckAccess(owner As CompilerSyntax.ClassDeclaration, access As Integer, name As String, span As CompilerSyntax.SourceLocation)
            If access <> 0 And Me.CurrentClass <> owner.Name Then
                If access <> 2 Or Not Me.IsSameOrDerived(Me.CurrentClass, owner.Name) Then
                    CompilerSyntax.Fail(span, "Member '" & name & "' is not accessible.")
                End If
            End If
        End Sub

        Private Sub CheckResolvedAccess(member As ResolvedMember, span As CompilerSyntax.SourceLocation)
            Dim access = MemberAccess(member.Declaration)
            If access = 0 Then
                Return
            End If
            Dim key = CompilerSyntax.NameKey(member.OwnerName)
            If Me.Classes.ContainsKey(key) Then
                Me.CheckAccess(Me.Classes[key], access, MemberName(member.Declaration), span)
            End If
        End Sub

        Private Sub CheckSignature(routine As CompilerSyntax.Routine)
            Me.RoutineType(routine)
            Dim parameters = New Scope(Nothing)
            For Each parameter In routine.Parameters
                parameters.Declare(parameter.Name, Me.CanonicalType(parameter.TypeName, parameter.Span), parameter.Span)
            Next parameter
        End Sub

        Private Function SignaturesMatch(required As CompilerSyntax.ClassMember, actual As CompilerSyntax.ClassMember, interfaceContract As Boolean) As Boolean
            If required.Method <> Nothing And actual.Method <> Nothing Then
                If Me.RoutineType(required.Method) <> Me.RoutineType(actual.Method) Or required.Method.Parameters.Count <> actual.Method.Parameters.Count Then
                    Return False
                End If
                For index As Integer = 0 To required.Method.Parameters.Count - 1
                    Dim expected = required.Method.Parameters[index]
                    Dim provided = actual.Method.Parameters[index]
                    If Me.CanonicalType(expected.TypeName, expected.Span) <> Me.CanonicalType(provided.TypeName, provided.Span) Then
                        Return False
                    End If
                Next index
                Return True
            End If
            If required.PropertyMember <> Nothing And actual.PropertyMember <> Nothing Then
                Dim expected = required.PropertyMember
                Dim provided = actual.PropertyMember
                Return Me.CanonicalType(expected.TypeName, expected.Span) = Me.CanonicalType(provided.TypeName, provided.Span) And (expected.IsReadOnly = provided.IsReadOnly Or (interfaceContract And expected.IsReadOnly))
            End If
            Return False
        End Function

        Private Sub ValidateInheritance(owner As CompilerSyntax.ClassDeclaration)
            Dim current = owner
            Dim visited = New Dictionary(Of String, Boolean)()
            While current <> Nothing
                Dim key = CompilerSyntax.NameKey(current.Name)
                If visited.ContainsKey(key) Then
                    CompilerSyntax.Fail(owner.Span, "Inheritance cycle involving class '" & current.Name & "'.")
                End If
                visited.Add(key, True)
                current = Me.BaseClass(current)
            End While
            Dim contracts = New Dictionary(Of String, Boolean)()
            For Each interfaceName In owner.Interfaces
                Dim key = CompilerSyntax.NameKey(interfaceName)
                If Not Me.Interfaces.ContainsKey(key) Then
                    CompilerSyntax.Fail(owner.Span, "Unknown interface '" & interfaceName & "'.")
                End If
                If contracts.ContainsKey(key) Then
                    CompilerSyntax.Fail(owner.Span, "Duplicate implemented interface '" & interfaceName & "'.")
                End If
                contracts.Add(key, True)
            Next interfaceName
        End Sub

        Private Sub ResolveInterfaceHierarchy(contract As CompilerSyntax.InterfaceDeclaration, active As Dictionary(Of String, Boolean))
            Dim key = CompilerSyntax.NameKey(contract.Name)
            If active.ContainsKey(key) Then
                CompilerSyntax.Fail(contract.Span, "Interface inheritance cycle involving '" & contract.Name & "'.")
            End If
            If Me.InterfaceAncestors.ContainsKey(key) Then
                Return
            End If
            active.Add(key, True)
            Dim ancestors = New List(Of String)()
            Dim members = New Dictionary(Of String, CompilerSyntax.ClassMember)()
            For Each member In contract.Members
                Dim memberKey = CompilerSyntax.NameKey(MemberName(member))
                If members.ContainsKey(memberKey) Then
                    CompilerSyntax.Fail(MemberSpan(member), "Duplicate interface member '" & MemberName(member) & "'.")
                End If
                If MemberAccess(member) <> 0 Or MemberVirtualKind(member) <> 0 Or memberKey = "NEW" Or member.Field <> Nothing Then
                    CompilerSyntax.Fail(MemberSpan(member), "An interface member must be a public method or property signature.")
                End If
                If member.Method <> Nothing Then
                    If member.Method.Body.Count <> 0 Then
                        CompilerSyntax.Fail(MemberSpan(member), "An interface member cannot have a body.")
                    End If
                    Me.CheckSignature(member.Method)
                Else
                    If member.PropertyMember.Getter <> Nothing Or member.PropertyMember.Setter <> Nothing Then
                        CompilerSyntax.Fail(MemberSpan(member), "An interface property cannot have a body.")
                    End If
                    Me.CanonicalType(member.PropertyMember.TypeName, member.PropertyMember.Span)
                End If
                members.Add(memberKey, member)
            Next member
            Dim directParents = New List(Of String)()
            For Each baseName In contract.BaseInterfaces
                Dim baseKey = CompilerSyntax.NameKey(baseName)
                If directParents.Contains(baseKey) Then
                    CompilerSyntax.Fail(contract.Span, "Duplicate base interface '" & baseName & "'.")
                End If
                If Not Me.Interfaces.ContainsKey(baseKey) Then
                    CompilerSyntax.Fail(contract.Span, "Unknown base interface '" & baseName & "'.")
                End If
                directParents.Add(baseKey)
                Me.ResolveInterfaceHierarchy(Me.Interfaces[baseKey], active)
                If Not ancestors.Contains(baseKey) Then
                    ancestors.Add(baseKey)
                End If
                For Each ancestor In Me.InterfaceAncestors[baseKey]
                    If Not ancestors.Contains(ancestor) Then
                        ancestors.Add(ancestor)
                    End If
                Next ancestor
                For Each inherited In Me.InterfaceMembers[baseKey]
                    If members.ContainsKey(inherited.Key) Then
                        If Not Me.SignaturesMatch(members[inherited.Key], inherited.Value, False) Then
                            CompilerSyntax.Fail(contract.Span, "Conflicting inherited interface member '" & MemberName(inherited.Value) & "'.")
                        End If
                    Else
                        members.Add(inherited.Key, inherited.Value)
                    End If
                Next inherited
            Next baseName
            active.Remove(key)
            Me.InterfaceAncestors.Add(key, ancestors)
            Me.InterfaceMembers.Add(key, members)
        End Sub

        Private Sub ValidateRecordLayout(record As CompilerSyntax.RecordDeclaration, active As Dictionary(Of String, Boolean), complete As Dictionary(Of String, Boolean))
            Dim key = CompilerSyntax.NameKey(record.Name)
            If complete.ContainsKey(key) Then
                Return
            End If
            If active.ContainsKey(key) Then
                CompilerSyntax.Fail(record.Span, "Inline record layout cycle involving '" & record.Name & "'.")
            End If
            active.Add(key, True)
            Dim names = New List(Of String)()
            For Each field In record.Fields
                Dim fieldKey = CompilerSyntax.NameKey(field.Name)
                If names.Contains(fieldKey) Then
                    CompilerSyntax.Fail(field.Span, "Duplicate record field '" & field.Name & "'.")
                End If
                names.Add(fieldKey)
                Dim fieldType = Me.CanonicalType(field.TypeName, field.Span)
                Dim typeKey = CompilerSyntax.NameKey(fieldType)
                If Me.Records.ContainsKey(typeKey) Then
                    Me.ValidateRecordLayout(Me.Records[typeKey], active, complete)
                End If
            Next field
            active.Remove(key)
            complete.Add(key, True)
        End Sub

        Private Sub CheckRoutineBody(routine As CompilerSyntax.Routine)
            Dim locals = New Scope(Nothing)
            If Me.CurrentClass <> "" Then
                locals.DeclareReadOnly("Me", Me.CurrentClass, routine.Span)
            End If
            For Each parameter In routine.Parameters
                locals.Declare(parameter.Name, Me.CanonicalType(parameter.TypeName, parameter.Span), parameter.Span)
            Next parameter
            Dim resultType = Me.RoutineType(routine)
            Dim body = routine.Body
            If CompilerSyntax.NameKey(routine.Name) = "NEW" And Me.CurrentClass <> "" Then
                Dim owner = Me.Classes[CompilerSyntax.NameKey(Me.CurrentClass)]
                Dim explicitCall As CompilerSyntax.Expression
                If body.Count > 0 Then
                    Dim first = body[0]
                    If first.Kind = "ExprStmt" And first.Value.Kind = "CallExpr" And first.Value.Left.Kind = "MemberExpr" And first.Value.Left.Left.Kind = "BaseExpr" And CompilerSyntax.NameKey(first.Value.Left.Text) = "NEW" Then
                        explicitCall = first.Value
                    End If
                End If
                If owner.BaseTypeName <> "" Then
                    Dim argumentScope = New Scope(Nothing)
                    For Each parameter In routine.Parameters
                        argumentScope.Declare(parameter.Name, Me.CanonicalType(parameter.TypeName, parameter.Span), parameter.Span)
                    Next parameter
                    Dim arguments = New List(Of CompilerSyntax.Expression)()
                    Dim span = routine.Span
                    If explicitCall <> Nothing Then
                        arguments = explicitCall.Arguments
                        span = explicitCall.Span
                    End If
                    Me.CheckBaseConstructor(owner, arguments, span, argumentScope)
                    If explicitCall <> Nothing Then
                        body = New List(Of CompilerSyntax.Statement)()
                        For index As Integer = 1 To routine.Body.Count - 1
                            body.Add(routine.Body[index])
                        Next index
                    End If
                ElseIf explicitCall <> Nothing Then
                    CompilerSyntax.Fail(explicitCall.Span, "MyBase requires a base class.")
                End If
            End If
            Dim alwaysReturns = Me.CheckStatements(body, locals, resultType)
            If resultType <> "Void" And Not alwaysReturns Then
                CompilerSyntax.Fail(routine.Span, "Function '" & routine.Name & "' must return a value on every path.")
            End If
        End Sub

        Private Sub CheckBaseConstructor(owner As CompilerSyntax.ClassDeclaration, arguments As List(Of CompilerSyntax.Expression), span As CompilerSyntax.SourceLocation, argumentScope As Scope)
            Dim baseOwner = Me.BaseClass(owner)
            Dim constructor = Me.FindMember(baseOwner, "New")
            If constructor = Nothing Then
                If arguments.Count <> 0 Then
                    CompilerSyntax.Fail(span, "Base class '" & baseOwner.Name & "' has a zero-argument default constructor.")
                End If
                Return
            End If
            If constructor.Method.Access = 1 Then
                CompilerSyntax.Fail(span, "Base constructor of '" & baseOwner.Name & "' is private.")
            End If
            Dim invocation = New CompilerSyntax.Expression("CallExpr", span)
            invocation.Arguments = arguments
            invocation.Text = baseOwner.Name
            Dim currentClass = Me.CurrentClass
            Me.CurrentClass = ""
            Try
                Me.CheckRoutineArguments(invocation, constructor.Method, argumentScope, Nothing)
            Finally
                Me.CurrentClass = currentClass
            End Try
        End Sub

        Private Sub CheckPropertyBody(propertyValue As CompilerSyntax.PropertyDeclaration)
            Dim propertyType = Me.CanonicalType(propertyValue.TypeName, propertyValue.Span)
            If propertyValue.Getter = Nothing Then
                If propertyValue.IsReadOnly Or propertyValue.Setter <> Nothing Then
                    CompilerSyntax.Fail(propertyValue.Span, "Property '" & propertyValue.Name & "' requires a Get block.")
                End If
                Return
            End If
            If propertyValue.IsReadOnly And propertyValue.Setter <> Nothing Then
                CompilerSyntax.Fail(propertyValue.Span, "Read-only property cannot have a Set block.")
            End If
            If Not propertyValue.IsReadOnly And propertyValue.Setter = Nothing Then
                CompilerSyntax.Fail(propertyValue.Span, "Writable property requires a Set block.")
            End If
            Dim getterScope = New Scope(Nothing)
            getterScope.DeclareReadOnly("Me", Me.CurrentClass, propertyValue.Span)
            If Not Me.CheckStatements(propertyValue.Getter, getterScope, propertyType) Then
                CompilerSyntax.Fail(propertyValue.Span, "Getter for '" & propertyValue.Name & "' must return a value on every path.")
            End If
            If propertyValue.Setter <> Nothing Then
                Dim setterScope = New Scope(Nothing)
                setterScope.DeclareReadOnly("Me", Me.CurrentClass, propertyValue.Span)
                setterScope.Declare("Value", propertyType, propertyValue.Span)
                Me.CheckStatements(propertyValue.Setter, setterScope, "Void")
            End If
        End Sub

        Private Sub ValidateClassContract(owner As CompilerSyntax.ClassDeclaration)
            Dim baseOwner = Me.BaseClass(owner)
            For Each member In owner.Members
                Dim name = MemberName(member)
                Dim constructor = CompilerSyntax.NameKey(name) = "NEW"
                Dim virtual = MemberVirtualKind(member)
                If virtual <> 0 And (MemberAccess(member) = 1 Or constructor Or member.Field <> Nothing) Then
                    CompilerSyntax.Fail(MemberSpan(member), "Member '" & name & "' cannot be abstract, overridable or override an inherited member.")
                End If
                If virtual = 3 Then
                    If Not owner.IsAbstract Then
                        CompilerSyntax.Fail(MemberSpan(member), "Abstract member '" & name & "' requires an abstract class.")
                    End If
                    If member.Method <> Nothing Then
                        If member.Method.Body.Count <> 0 Then
                            CompilerSyntax.Fail(MemberSpan(member), "Abstract method must not have a body.")
                        End If
                    ElseIf member.PropertyMember.Getter <> Nothing Or member.PropertyMember.Setter <> Nothing Then
                        CompilerSyntax.Fail(MemberSpan(member), "Abstract property must not have a body.")
                    End If
                End If
                Dim inherited As ResolvedMember
                If Not constructor Then
                    inherited = Me.FindClassMember(baseOwner, name)
                End If
                If virtual = 2 Then
                    If inherited = Nothing Or MemberVirtualKind(inherited.Declaration) = 0 Then
                        CompilerSyntax.Fail(MemberSpan(member), "Cannot override '" & name & "': no overridable base member exists.")
                    End If
                    If MemberAccess(member) <> MemberAccess(inherited.Declaration) Or Not Me.SignaturesMatch(inherited.Declaration, member, False) Then
                        CompilerSyntax.Fail(MemberSpan(member), "Override of '" & name & "' must match the base member signature and access.")
                    End If
                ElseIf inherited <> Nothing Then
                    CompilerSyntax.Fail(MemberSpan(member), "Member '" & name & "' would hide an inherited member.")
                End If
            Next member
            If baseOwner <> Nothing And Me.FindMember(owner, "New") = Nothing Then
                Me.CheckBaseConstructor(owner, New List(Of CompilerSyntax.Expression)(), owner.Span, New Scope(Nothing))
            End If
            Dim current = owner
            Dim effectiveNames = New Dictionary(Of String, Boolean)()
            Dim requirements = New Dictionary(Of String, CompilerSyntax.ClassMember)()
            While current <> Nothing
                For Each implemented In current.Interfaces
                    For Each requirement In Me.InterfaceMembers[CompilerSyntax.NameKey(implemented)]
                        If Not requirements.ContainsKey(requirement.Key) Then
                            requirements.Add(requirement.Key, requirement.Value)
                        ElseIf Me.SignaturesMatch(requirements[requirement.Key], requirement.Value, True) Then
                            requirements[requirement.Key] = requirement.Value
                        ElseIf Not Me.SignaturesMatch(requirement.Value, requirements[requirement.Key], True) Then
                            CompilerSyntax.Fail(owner.Span, "Conflicting interface contracts for '" & MemberName(requirement.Value) & "'.")
                        End If
                    Next requirement
                Next implemented
                If Not owner.IsAbstract Then
                    For Each member In current.Members
                        Dim key = CompilerSyntax.NameKey(MemberName(member))
                        If Not effectiveNames.ContainsKey(key) Then
                            effectiveNames.Add(key, True)
                            If MemberVirtualKind(member) = 3 Then
                                CompilerSyntax.Fail(owner.Span, "Class '" & owner.Name & "' must implement abstract member '" & MemberName(member) & "'.")
                            End If
                        End If
                    Next member
                End If
                current = Me.BaseClass(current)
            End While
            For Each requirement In requirements
                Dim implementation = Me.FindClassMember(owner, MemberName(requirement.Value))
                If implementation <> Nothing Or Not owner.IsAbstract Then
                    If implementation = Nothing Or MemberAccess(implementation.Declaration) <> 0 Or Me.IsWriteOnlyApiProperty(implementation.Declaration) Or Not Me.SignaturesMatch(requirement.Value, implementation.Declaration, True) Then
                        CompilerSyntax.Fail(owner.Span, "Class '" & owner.Name & "' does not implement member '" & MemberName(requirement.Value) & "' of its interface with a matching public signature.")
                    End If
                End If
            Next requirement
        End Sub

        Private Sub CheckTypeName(name As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.PrimitiveTypes.ContainsKey(key) Or key = "LIST" Or key = "DICTIONARY" Or key = "KEYVALUEPAIR" Or key = "NOTHING" Or key = "VOID" Or key = "API" Then
                CompilerSyntax.Fail(span, "Type name '" & name & "' conflicts with a built-in type.")
            End If
        End Sub

        Public Sub Check(tree As CompilerSyntax.ProgramTree)
            Me.Classes.Add("API", CompilerApi.Declaration())
            For Each declaration In tree.Classes
                Me.CheckTypeName(declaration.Name, declaration.Span)
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.Classes.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Class '" & declaration.Name & "' is already declared.")
                End If
                Me.Classes.Add(key, declaration)
            Next declaration
            For Each declaration In tree.Enums
                Me.CheckTypeName(declaration.Name, declaration.Span)
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.Classes.ContainsKey(key) Or Me.Enums.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Type '" & declaration.Name & "' is already declared.")
                End If
                Me.Enums.Add(key, declaration)
                Dim names = New Dictionary(Of String, Boolean)()
                Dim values = New Dictionary(Of Integer, Boolean)()
                If declaration.Members.Count = 0 Then
                    CompilerSyntax.Fail(declaration.Span, "An enumeration requires at least one member.")
                End If
                For Each item In declaration.Members
                    Dim itemKey = CompilerSyntax.NameKey(item.Name)
                    If names.ContainsKey(itemKey) Then
                        CompilerSyntax.Fail(item.Span, "Duplicate enumeration member '" & item.Name & "'.")
                    End If
                    names.Add(itemKey, True)
                    If values.ContainsKey(item.Value) Then
                        CompilerSyntax.Fail(item.Span, "Value " & ToStr(item.Value) & " is already used in enumeration '" & declaration.Name & "'.")
                    End If
                    values.Add(item.Value, True)
                Next item
            Next declaration
            For Each declaration In tree.Interfaces
                Me.CheckTypeName(declaration.Name, declaration.Span)
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.Classes.ContainsKey(key) Or Me.Enums.ContainsKey(key) Or Me.Interfaces.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Type '" & declaration.Name & "' is already declared.")
                End If
                Me.Interfaces.Add(key, declaration)
            Next declaration
            For Each declaration In tree.Records
                Me.CheckTypeName(declaration.Name, declaration.Span)
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.Classes.ContainsKey(key) Or Me.Enums.ContainsKey(key) Or Me.Interfaces.ContainsKey(key) Or Me.Records.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Type '" & declaration.Name & "' is already declared.")
                End If
                Me.Records.Add(key, declaration)
            Next declaration
            For Each declaration In tree.Classes
                Me.ValidateInheritance(declaration)
            Next declaration
            Dim activeInterfaces = New Dictionary(Of String, Boolean)()
            For Each declaration In tree.Interfaces
                Me.ResolveInterfaceHierarchy(declaration, activeInterfaces)
            Next declaration
            Me.ValidateGenericConstraints()
            Dim activeRecords = New Dictionary(Of String, Boolean)()
            Dim completeRecords = New Dictionary(Of String, Boolean)()
            For Each declaration In tree.Records
                Me.ValidateRecordLayout(declaration, activeRecords, completeRecords)
            Next declaration
            ' Register all signatures before checking bodies, including recursive
            ' and mutually recursive functions and forward calls.
            For Each routine In tree.Routines
                Dim key = CompilerSyntax.NameKey(routine.Name)
                If Me.Routines.ContainsKey(key) Then
                    CompilerSyntax.Fail(routine.Span, "Routine '" & routine.Name & "' is already declared.")
                End If
                Me.CheckSignature(routine)
                Me.Routines.Add(key, routine)
            Next routine

            For Each declaration In tree.Classes
                Dim names = New Scope(Nothing)
                For Each member In declaration.Members
                    If member.Field <> Nothing Then
                        names.Declare(member.Field.Name, Me.CanonicalType(member.Field.TypeName, member.Field.Span), member.Field.Span)
                    ElseIf member.PropertyMember <> Nothing Then
                        names.Declare(member.PropertyMember.Name, Me.CanonicalType(member.PropertyMember.TypeName, member.PropertyMember.Span), member.PropertyMember.Span)
                    Else
                        names.Declare(member.Method.Name, Me.RoutineType(member.Method), member.Method.Span)
                        Me.CheckSignature(member.Method)
                    End If
                    If CompilerSyntax.NameKey(MemberName(member)) = "NEW" Then
                        If member.Method = Nothing Or member.Method.ReturnType <> "" Then
                            CompilerSyntax.Fail(MemberSpan(member), "A constructor must be a Sub.")
                        End If
                    End If
                Next member
            Next declaration
            For Each declaration In tree.Classes
                Me.ValidateClassContract(declaration)
            Next declaration

            For Each routine In tree.Routines
                Me.CurrentModulePrefix = ModulePrefix(routine.Name)
                Me.CheckRoutineBody(routine)
            Next routine
            For Each declaration In tree.Classes
                Me.CurrentClass = declaration.Name
                Me.CurrentModulePrefix = ModulePrefix(declaration.Name)
                For Each member In declaration.Members
                    If MemberVirtualKind(member) <> 3 Then
                        If member.Method <> Nothing Then
                            Me.CheckRoutineBody(member.Method)
                        ElseIf member.PropertyMember <> Nothing Then
                            Me.CheckPropertyBody(member.PropertyMember)
                        End If
                    End If
                Next member
            Next declaration
            Me.CurrentClass = ""
            Me.CurrentModulePrefix = ""
            Me.CheckStatements(tree.Statements, New Scope(Nothing), "")
        End Sub

        Private Function CheckStatements(nodes As List(Of CompilerSyntax.Statement), locals As Scope, returnType As String) As Boolean
            Dim alwaysReturns = False
            For Each node In nodes
                ' Type-check unreachable statements as well as reachable ones.
                Dim returns = Me.CheckStatement(node, locals, returnType)
                alwaysReturns = alwaysReturns Or returns
            Next node
            Return alwaysReturns
        End Function

        Private Function IsCapture(node As CompilerSyntax.Statement) As Boolean
            Dim value = node.Value
            If value = Nothing Or value.Kind <> "MemberExpr" Or value.Text <> CompilerSyntax.CaptureFieldPrefix & node.Name Then
                Return False
            End If
            Return value.Left.Kind = "NameExpr" And value.Left.Text = "Me"
        End Function

        Private Sub CheckDeclaration(node As CompilerSyntax.Statement, locals As Scope)
            Dim initializerType = ""
            If node.Value <> Nothing Then
                initializerType = Me.CheckValue(node.Value, locals)
            End If
            If node.DeclaredType = "" Then
                If initializerType = "" Or initializerType = "Nothing" Then
                    CompilerSyntax.Fail(node.Span, "Specify a type for '" & node.Name & "'.")
                End If
                node.ValueType = initializerType
            Else
                node.ValueType = Me.CanonicalType(node.DeclaredType, node.Span)
                If node.Value <> Nothing Then
                    Me.RequireAssignable(node.ValueType, initializerType, node.Value.Span, "Variable '" & node.Name & "'")
                End If
            End If
            If Me.IsCapture(node) Then
                locals.DeclareReadOnly(node.Name, node.ValueType, node.Span)
            Else
                locals.Declare(node.Name, node.ValueType, node.Span)
            End If
        End Sub

        Private Sub CheckReturn(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            If locals.InFinally Then
                CompilerSyntax.Fail(node.Span, "Return is not permitted inside Finally.")
            End If
            If returnType = "" Then
                CompilerSyntax.Fail(node.Span, "Return is only permitted inside a routine.")
            End If
            If returnType = "Void" Then
                If node.Value <> Nothing Then
                    CompilerSyntax.Fail(node.Span, "This routine cannot return a value.")
                End If
                Return
            End If
            If node.Value = Nothing Then
                CompilerSyntax.Fail(node.Span, "Return requires a value of type " & returnType & ".")
            End If
            Me.RequireAssignable(returnType, Me.CheckValue(node.Value, locals), node.Value.Span, "Return")
        End Sub

        Private Sub CheckFor(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            Me.RequireAssignable("Integer", Me.CheckValue(node.Value, locals), node.Value.Span, "For start")
            Me.RequireAssignable("Integer", Me.CheckValue(node.Limit, locals), node.Limit.Span, "For end")
            If node.StepValue <> Nothing Then
                Me.RequireAssignable("Integer", Me.CheckValue(node.StepValue, locals), node.StepValue.Span, "For step")
            End If
            Dim bodyScope = New Scope(locals)
            bodyScope.ForLoop = LoopReach.Open
            If node.DeclaredType <> "" Then
                Me.RequireAssignable("Integer", Me.CanonicalType(node.DeclaredType, node.Span), node.Span, "For variable")
                bodyScope.Declare(node.Name, "Integer", node.Span)
            Else
                Me.RequireAssignable("Integer", locals.Lookup(node.Name, node.Span), node.Span, "For variable")
                If locals.IsReadOnly(node.Name) Then
                    CompilerSyntax.Fail(node.Span, "For variable '" & node.Name & "' is read-only.")
                End If
            End If
            node.ValueType = "Integer"
            Me.CheckStatements(node.Body, bodyScope, returnType)
        End Sub

        Private Sub CheckForEach(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            Dim sourceType = Me.CheckValue(node.Value, locals)
            Dim itemType = ""
            If IsArrayType(sourceType) Then
                itemType = Left(sourceType, Len(sourceType) - 2)
            Else
                Dim definition = TypeDefinition(sourceType)
                Dim arguments = Me.CheckedTypeArguments(sourceType)
                If definition = "List" Then
                    itemType = arguments[0]
                ElseIf definition = "Dictionary" Then
                    itemType = FormatType("KeyValuePair", arguments)
                Else
                    CompilerSyntax.Fail(node.Span, "For Each requires an array or collection.")
                End If
            End If
            Dim variableType = itemType
            If node.DeclaredType <> "" Then
                variableType = Me.CanonicalType(node.DeclaredType, node.Span)
                Me.RequireAssignable(variableType, itemType, node.Span, "For Each variable")
            End If
            node.ValueType = variableType
            Dim bodyScope = New Scope(locals)
            bodyScope.ForLoop = LoopReach.Open
            bodyScope.Declare(node.Name, variableType, node.Span)
            Me.CheckStatements(node.Body, bodyScope, returnType)
        End Sub

        Private Function CheckTry(node As CompilerSyntax.Statement, locals As Scope, returnType As String) As Boolean
            If node.CatchSpan = Nothing And node.FinallySpan = Nothing Then
                CompilerSyntax.Fail(node.Span, "Try requires Catch or Finally.")
            End If
            Dim bodyExits = Me.CheckStatements(node.Body, New Scope(locals), returnType)
            Dim handlerExits = True
            If node.CatchSpan <> Nothing Then
                Dim handler = New Scope(locals)
                handler.InCatch = True
                If node.CatchName <> "" Then
                    handler.DeclareReadOnly(node.CatchName, "Exception", node.CatchSpan)
                End If
                handlerExits = Me.CheckStatements(node.CatchBody, handler, returnType)
            End If
            Dim cleanupExits = False
            If node.FinallySpan <> Nothing Then
                Dim cleanup = New Scope(locals)
                cleanup.EnterFinally()
                cleanupExits = Me.CheckStatements(node.FinallyBody, cleanup, returnType)
            End If
            Return cleanupExits Or (bodyExits And handlerExits)
        End Function

        Private Sub CheckAsync(node As CompilerSyntax.Statement, locals As Scope)
            Dim operation = "Async"
            If node.IsWait Then
                operation = "Wait"
            End If
            Dim resultType = Me.CanonicalType(node.DeclaredType, node.Span)
            Dim sender = node.Value
            If sender.Kind <> "CallExpr" Then
                sender = New CompilerSyntax.Expression("CallExpr", sender.Span)
                sender.Left = node.Value
                sender.Text = node.Value.Text
                sender.Arguments = New List(Of CompilerSyntax.Expression)()
            End If
            Dim senderType = Me.CheckExpression(sender, locals)
            node.BoundSender = sender
            If senderType = "Void" Then
                senderType = "Nothing"
            End If
            Me.RequireAssignable(resultType, senderType, node.Value.Span, operation & " sender result")
            Me.CheckAsyncHandler(node.Target, resultType, operation, locals)
            If node.Limit <> Nothing Then
                If Not node.IsWait Then
                    CompilerSyntax.Fail(node.Limit.Span, "Only Wait may have a timeout.")
                End If
                Me.CheckTimeout(node.Limit, operation, locals)
            End If
        End Sub

        Private Sub CheckTimeout(timeout As CompilerSyntax.Expression, operation As String, locals As Scope)
            Dim timeoutType = Me.CheckValue(timeout, locals)
            If Not IsNumeric(timeoutType) And timeoutType <> "Duration" Then
                CompilerSyntax.Fail(timeout.Span, operation & " timeout must be a Duration or number of seconds.")
            End If
        End Sub

        Private Sub CheckAsyncHandler(reference As CompilerSyntax.Expression, resultType As String, operation As String, locals As Scope)
            Dim handler As CompilerSyntax.Routine
            If reference.Kind = "NameExpr" Then
                Dim key = CompilerSyntax.NameKey(reference.Text)
                If Not Me.Routines.ContainsKey(key) Then
                    CompilerSyntax.Fail(reference.Span, operation & " handler must name a user routine.")
                End If
                handler = Me.Routines[key]
            Else
                If reference.Kind <> "MemberExpr" Then
                    CompilerSyntax.Fail(reference.Span, operation & " handler must name a user routine or method.")
                End If
                If CompilerSyntax.NameKey(reference.Text) = "NEW" Then
                    CompilerSyntax.Fail(reference.Span, operation & " handler cannot be a constructor.")
                End If
                Dim receiverType = Me.CheckReceiverType(reference.Left, locals)
                Dim resolved = Me.ResolveReferenceMember(receiverType, reference.Text)
                If resolved = Nothing Or resolved.Declaration.Method = Nothing Then
                    CompilerSyntax.Fail(reference.Span, operation & " handler must name a method.")
                End If
                Me.CheckResolvedAccess(resolved, reference.Span)
                If reference.Left.Kind = "BaseExpr" And resolved.Declaration.Method.VirtualKind = 3 Then
                    CompilerSyntax.Fail(reference.Span, "Cannot access an abstract base member.")
                End If
                handler = resolved.Declaration.Method
            End If
            If handler.Parameters.Count <> 1 Then
                CompilerSyntax.Fail(reference.Span, operation & " handler must have exactly one parameter.")
            End If
            Dim parameter = handler.Parameters[0]
            Me.RequireAssignable(Me.CanonicalType(parameter.TypeName, parameter.Span), resultType, reference.Span, operation & " handler parameter")
        End Sub

        ' Watch(path, handler[, timeout]) and path.Watch(handler[, timeout]) schedule their handler
        ' as Async does, but deliver a path to it for every change. A user's own Watch takes precedence.
        Private Function BindWatch(node As CompilerSyntax.Expression, locals As Scope) As CompilerSyntax.Statement
            Dim callee = node.Left
            If callee = Nothing Then
                Return Nothing
            End If
            If CompilerSyntax.NameKey(callee.Text) <> "WATCH" Then
                Return Nothing
            End If
            Dim path As CompilerSyntax.Expression
            Dim first = 0
            If callee.Kind = "MemberExpr" Then
                If callee.Left.Kind = "BaseExpr" Or Me.IsUserRoutine(Me.CurrentModulePrefix & callee.Text) Then
                    Return Nothing
                End If
                If Me.CheckReceiverType(callee.Left, locals) <> "String" Then
                    Return Nothing
                End If
                path = callee.Left
            Else
                If (callee.Kind = "NameExpr" And Me.IsUserRoutine(callee.Text)) Or node.Arguments.Count = 0 Then
                    Return Nothing
                End If
                path = node.Arguments[0]
                first = 1
            End If
            If node.TypeArguments <> Nothing Then
                CompilerSyntax.Fail(node.Span, "Explicit generic arguments require a generic routine or method.")
            End If
            Dim count = node.Arguments.Count - first
            If count < 1 Or count > 3 Then
                CompilerSyntax.Fail(node.Span, "Watch expects a path and a handler, then optionally a timeout and True to include subdirectories.")
            End If
            Dim sender = New CompilerSyntax.Expression("CallExpr", node.Span)
            sender.Left = New CompilerSyntax.Expression("BuiltinNameExpr", callee.Span)
            sender.Left.Text = "Watch"
            sender.Text = "Watch"
            sender.Arguments = New List(Of CompilerSyntax.Expression)()
            sender.Arguments.Add(path)
            Me.RequireAssignable("String", Me.CheckValue(path, locals), path.Span, "Watch path")
            Dim result = New CompilerSyntax.Statement("AsyncStmt", node.Span)
            result.DeclaredType = "String"
            result.Target = node.Arguments[first]
            Me.CheckAsyncHandler(result.Target, "String", "Watch", locals)
            If count > 1 Then
                Dim timeout = node.Arguments[first + 1]
                If count = 3 Or Me.CheckValue(timeout, locals) <> "Boolean" Then
                    Me.CheckTimeout(timeout, "Watch", locals)
                End If
                sender.Arguments.Add(timeout)
            End If
            If count = 3 Then
                Dim includeSubdirectories = node.Arguments[first + 2]
                Me.RequireAssignable("Boolean", Me.CheckValue(includeSubdirectories, locals), includeSubdirectories.Span, "Watch includeSubdirectories")
                sender.Arguments.Add(includeSubdirectories)
            End If
            result.Value = sender
            result.BoundSender = sender
            Return result
        End Function

        Private Function IsUserRoutine(name As String) As Boolean
            If Me.Routines.ContainsKey(CompilerSyntax.NameKey(name)) Then
                Return True
            End If
            If Me.GenericContext = Nothing Then
                Return False
            End If
            Return Me.GenericContext.HasRoutine(name)
        End Function

        Private Function CheckStatement(node As CompilerSyntax.Statement, locals As Scope, returnType As String) As Boolean
            If node.Kind = "DimStmt" Then
                Me.CheckDeclaration(node, locals)
                Return False
            End If
            If node.Kind = "AssignStmt" Then
                Dim targetType = Me.CheckTarget(node.Target, locals)
                Me.RequireAssignable(targetType, Me.CheckValue(node.Value, locals), node.Value.Span, "Assignment")
                Return False
            End If
            If node.Kind = "PrintStmt" Then
                Me.CheckValue(node.Value, locals)
                Return False
            End If
            If node.Kind = "ExprStmt" Then
                If node.Value.Kind <> "CallExpr" Then
                    CompilerSyntax.Fail(node.Span, "Only a routine call can be used as a statement.")
                End If
                node.BoundWatch = Me.BindWatch(node.Value, locals)
                If node.BoundWatch = Nothing Then
                    Me.CheckExpression(node.Value, locals)
                End If
                Return False
            End If
            If node.Kind = "ReturnStmt" Then
                Me.CheckReturn(node, locals, returnType)
                Return True
            End If
            If node.Kind = "IfStmt" Then
                Me.RequireAssignable("Boolean", Me.CheckValue(node.Value, locals), node.Value.Span, "Condition")
                Dim thenReturns = Me.CheckStatements(node.Body, New Scope(locals), returnType)
                Dim elseReturns = Me.CheckStatements(node.ElseBody, New Scope(locals), returnType)
                Return thenReturns And elseReturns
            End If
            If node.Kind = "WhileStmt" Then
                Me.RequireAssignable("Boolean", Me.CheckValue(node.Value, locals), node.Value.Span, "Condition")
                Dim bodyScope = New Scope(locals)
                bodyScope.WhileLoop = LoopReach.Open
                Me.CheckStatements(node.Body, bodyScope, returnType)
                Return False
            End If
            If node.Kind = "ForStmt" Then
                Me.CheckFor(node, locals, returnType)
                Return False
            End If
            If node.Kind = "ForEachStmt" Then
                Me.CheckForEach(node, locals, returnType)
                Return False
            End If
            If node.Kind = "TryStmt" Then
                Return Me.CheckTry(node, locals, returnType)
            End If
            If node.Kind = "TransactionStmt" Then
                Return Me.CheckStatements(node.Body, New Scope(locals), returnType)
            End If
            If node.Kind = "AsyncStmt" Then
                Me.CheckAsync(node, locals)
                Return False
            End If
            If node.Kind = "ThrowStmt" Then
                If node.Value = Nothing Then
                    If Not locals.InCatch Then
                        CompilerSyntax.Fail(node.Span, "Throw without a value is only permitted inside Catch.")
                    End If
                Else
                    Dim thrownType = Me.CheckValue(node.Value, locals)
                    If thrownType <> "String" And thrownType <> "Exception" Then
                        CompilerSyntax.Fail(node.Span, "Throw expects String or Exception.")
                    End If
                End If
                Return True
            End If
            ' Neither can complete normally, and both occur only within a loop, whose own result is unaffected.
            If node.Kind = "ExitStmt" Then
                Me.CheckLoopControl("Exit", node, locals)
                Return True
            End If
            If node.Kind = "ContinueStmt" Then
                Me.CheckLoopControl("Continue", node, locals)
                Return True
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported statement: " & node.Kind)
            Return False
        End Function

        Private Sub CheckLoopControl(word As String, node As CompilerSyntax.Statement, locals As Scope)
            Dim reach = LoopReach.None
            If node.Name = "For" Then
                reach = locals.ForLoop
            ElseIf node.Name = "While" Then
                reach = locals.WhileLoop
            Else
                CompilerSyntax.Fail(node.Span, "Unknown loop '" & node.Name & "'.")
            End If
            If reach = LoopReach.Closed Then
                CompilerSyntax.Fail(node.Span, word & " " & node.Name & " is not permitted to leave a Finally block.")
            End If
            If reach = LoopReach.None Then
                CompilerSyntax.Fail(node.Span, word & " " & node.Name & " is only permitted inside a " & node.Name & " loop.")
            End If
        End Sub

        Private Function CheckValue(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim valueType = Me.CheckExpression(node, locals)
            If valueType = "Void" Then
                CompilerSyntax.Fail(node.Span, "A Sub call does not produce a value.")
            End If
            Return valueType
        End Function

        Private Function CheckTarget(node As CompilerSyntax.Expression, locals As Scope) As String
            If node.Kind = "NameExpr" Then
                If locals.IsReadOnly(node.Text) Then
                    CompilerSyntax.Fail(node.Span, "Variable '" & node.Text & "' is read-only.")
                End If
            ElseIf node.Kind = "MemberExpr" Then
                Dim ownerType = Me.CheckReceiverType(node.Left, locals)
                Dim nativeProperty = CompilerNative.PropertyType(ownerType, node.Text)
                If nativeProperty <> "" Then
                    If Not CompilerNative.IsWritable(ownerType, node.Text) Then
                        CompilerSyntax.Fail(node.Span, "Property '" & node.Text & "' is read-only.")
                    End If
                    node.ValueType = nativeProperty
                    Return nativeProperty
                End If
                Dim key = CompilerSyntax.NameKey(ownerType)
                If Me.Records.ContainsKey(key) Then
                    Me.RequireWritableRecordStorage(node.Left, locals)
                Else
                    Dim member = Me.ResolveReferenceMember(ownerType, node.Text)
                    If member = Nothing Then
                        CompilerSyntax.Fail(node.Span, "Member is read-only or is not a class field or property.")
                    End If
                    If member.Declaration.PropertyMember <> Nothing And member.Declaration.PropertyMember.IsReadOnly Then
                        CompilerSyntax.Fail(node.Span, "Property '" & node.Text & "' is read-only.")
                    End If
                    If Me.IsWriteOnlyApiProperty(member.Declaration) Then
                        node.ValueType = "String"
                        Return "String"
                    End If
                    ' The receiver and member have already been resolved.
                    node.ValueType = Me.ReadResolvedMember(node, member)
                    Return node.ValueType
                End If
            ElseIf node.Kind <> "IndexExpr" Then
                CompilerSyntax.Fail(node.Span, "Assignment requires a variable, field or indexed element.")
            End If
            Return Me.CheckValue(node, locals)
        End Function

        Private Sub RequireWritableRecordStorage(node As CompilerSyntax.Expression, locals As Scope)
            If node.Kind = "NameExpr" And Not locals.IsReadOnly(node.Text) Then
                Return
            End If
            If node.Kind = "IndexExpr" Then
                Return
            End If
            If node.Kind = "MemberExpr" Then
                Dim ownerType = Me.CheckReceiverType(node.Left, locals)
                If Me.Records.ContainsKey(CompilerSyntax.NameKey(ownerType)) Then
                    Me.RequireWritableRecordStorage(node.Left, locals)
                    Return
                End If
                Dim member = Me.ResolveReferenceMember(ownerType, node.Text)
                If member <> Nothing And member.Declaration.Field <> Nothing Then
                    Return
                End If
            End If
            CompilerSyntax.Fail(node.Span, "Updating a value type field requires writable storage.")
        End Sub

        Private Function CheckReceiverType(node As CompilerSyntax.Expression, locals As Scope) As String
            If node.Kind = "BaseExpr" Then
                If Me.CurrentClass = "" Then
                    CompilerSyntax.Fail(node.Span, "MyBase requires an instance member of a derived class.")
                End If
                Dim owner = Me.BaseClass(Me.Classes[CompilerSyntax.NameKey(Me.CurrentClass)])
                If owner = Nothing Then
                    CompilerSyntax.Fail(node.Span, "MyBase requires a base class.")
                End If
                node.ValueType = owner.Name
                Return owner.Name
            End If
            Return Me.CheckValue(node, locals)
        End Function

        Private Function CheckIndex(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim receiverType = Me.CheckReceiverType(node.Left, locals)
            Dim indexType = Me.CheckValue(node.Right, locals)
            If IsArrayType(receiverType) Then
                Me.RequireAssignable("Integer", indexType, node.Right.Span, "Array index")
                Return Left(receiverType, Len(receiverType) - 2)
            End If
            Dim definition = TypeDefinition(receiverType)
            Dim arguments = Me.CheckedTypeArguments(receiverType)
            If definition = "List" Then
                Me.RequireAssignable("Integer", indexType, node.Right.Span, "List index")
                Return arguments[0]
            End If
            If definition = "Dictionary" Then
                Me.RequireAssignable(arguments[0], indexType, node.Right.Span, "Dictionary key")
                Return arguments[1]
            End If
            CompilerSyntax.Fail(node.Span, "Type '" & receiverType & "' cannot be indexed.")
            Return ""
        End Function

        Private Function CheckMember(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim key = CompilerSyntax.NameKey(node.Text)
            If node.Left.Kind = "NameExpr" And Not locals.Exists(node.Left.Text) Then
                Dim enumKey = CompilerSyntax.NameKey(node.Left.Text)
                If Me.Enums.ContainsKey(enumKey) Then
                    Dim declaration = Me.Enums[enumKey]
                    For Each item In declaration.Members
                        If CompilerSyntax.NameKey(item.Name) = key Then
                            node.Left.ValueType = declaration.Name
                            Return declaration.Name
                        End If
                    Next item
                    CompilerSyntax.Fail(node.Span, "Unknown enumeration member '" & node.Text & "'.")
                End If
            End If
            Dim receiverType = Me.CheckReceiverType(node.Left, locals)
            ' Declared class and interface members cannot overlap native or
            ' collection properties because those type names are reserved.
            Dim member = Me.ResolveReferenceMember(receiverType, node.Text)
            If member <> Nothing Then
                Return Me.ReadResolvedMember(node, member)
            End If
            If IsArrayType(receiverType) Then
                If key = "LEN" Then
                    node.NullableArrayLength = True
                    Return "Integer?"
                End If
                If key = "LENGTH" Then
                    Return "Integer"
                End If
            End If
            Dim nativeProperty = CompilerNative.PropertyType(receiverType, node.Text)
            If nativeProperty <> "" Then
                Return nativeProperty
            End If
            Dim definition = TypeDefinition(receiverType)
            If definition = "List" Or definition = "Dictionary" Then
                If key = "COUNT" Or key = "LENGTH" Then
                    Return "Integer"
                End If
            End If
            If definition = "KeyValuePair" Then
                Dim arguments = Me.CheckedTypeArguments(receiverType)
                If key = "KEY" Then
                    Return arguments[0]
                End If
                If key = "VALUE" Then
                    Return arguments[1]
                End If
            End If
            If receiverType = "BinaryData" Then
                If key = "LENGTH" Then
                    Return "Integer"
                End If
                If key = "BASE64" Or key = "MIMETYPE" Then
                    Return "String"
                End If
            End If
            If receiverType = "Exception" Then
                If key = "MESSAGE" Or key = "SOURCE" Then
                    Return "String"
                End If
                If key = "LINE" Or key = "COLUMN" Then
                    Return "Integer"
                End If
            End If
            Dim classKey = CompilerSyntax.NameKey(receiverType)
            If Me.Records.ContainsKey(classKey) Then
                Dim field = Me.FindRecordField(Me.Records[classKey], node.Text)
                If field <> Nothing Then
                    Return Me.CanonicalType(field.TypeName, field.Span)
                End If
            End If
            CompilerSyntax.Fail(node.Span, "Type '" & receiverType & "' has no field or property '" & node.Text & "'.")
            Return ""
        End Function

        Private Function ReadResolvedMember(node As CompilerSyntax.Expression, member As ResolvedMember) As String
            Me.CheckResolvedAccess(member, node.Span)
            If Me.IsWriteOnlyApiProperty(member.Declaration) Then
                CompilerSyntax.Fail(node.Span, "Property 'AuthToken' is write-only.")
            End If
            If node.Left.Kind = "BaseExpr" And MemberVirtualKind(member.Declaration) = 3 Then
                CompilerSyntax.Fail(node.Span, "Cannot access an abstract base member.")
            End If
            Return Me.MemberValueType(member.Declaration, node.Span)
        End Function

        Private Function IsWriteOnlyApiProperty(member As CompilerSyntax.ClassMember) As Boolean
            Dim propertyValue = member.PropertyMember
            Return propertyValue <> Nothing And propertyValue.Span.SourceName = "<native API>" And CompilerSyntax.NameKey(propertyValue.Name) = "AUTHTOKEN"
        End Function

        Private Function CheckCreation(node As CompilerSyntax.Expression, locals As Scope) As String
            If Me.GenericContext <> Nothing And Me.GenericContext.HasClass(node.Text) Then
                Me.GenericContext.SpecializeCreation(node, Me.ArgumentTypes(node, locals, Nothing))
                Return Me.CheckCreation(node, locals)
            End If
            Dim resultType = Me.CanonicalType(node.Text, node.Span)
            Dim definition = TypeDefinition(resultType)
            If definition = "List" Or definition = "Dictionary" Then
                Me.RequireCount(node, 0)
                Return resultType
            End If
            If CompilerNative.IsType(resultType) Then
                Dim argumentTypes = Me.NativeArguments(node, locals)
                Dim enumArgument = False
                If argumentTypes.Count > 0 Then
                    enumArgument = Me.Enums.ContainsKey(CompilerSyntax.NameKey(argumentTypes[0]))
                End If
                Return CompilerNative.CheckCreation(resultType, argumentTypes, enumArgument, node.Span)
            End If
            If resultType = "Exception" Then
                Me.RequireCount(node, 1)
                Me.RequireAssignable("String", Me.CheckValue(node.Arguments[0], locals), node.Span, "Exception message")
                Return resultType
            End If
            Dim key = CompilerSyntax.NameKey(resultType)
            If Me.Records.ContainsKey(key) Then
                Me.RequireCount(node, 0)
                Return resultType
            End If
            If Me.Classes.ContainsKey(key) Then
                Dim declaration = Me.Classes[key]
                If declaration.IsAbstract Then
                    CompilerSyntax.Fail(node.Span, "Abstract class '" & declaration.Name & "' cannot be instantiated.")
                End If
                Dim member = Me.FindMember(declaration, "New")
                If member = Nothing Then
                    Me.RequireCount(node, 0)
                Else
                    If member.Method = Nothing Then
                        CompilerSyntax.Fail(node.Span, "Invalid class constructor.")
                    End If
                    Me.CheckAccess(declaration, member.Method.Access, "New", node.Span)
                    Me.CheckRoutineArguments(node, member.Method, locals, Nothing)
                End If
                Return resultType
            End If
            CompilerSyntax.Fail(node.Span, "Type '" & resultType & "' cannot be constructed directly.")
            Return ""
        End Function

        Private Function CheckExpression(node As CompilerSyntax.Expression, locals As Scope) As String
            If node.Kind = "LiteralExpr" Then
                If Not IsScalar(node.ValueType) And node.ValueType <> "Nothing" And node.ValueType <> "Decimal" Then
                    CompilerSyntax.Fail(node.Span, "Unsupported literal type: " & node.ValueType)
                End If
                Return node.ValueType
            End If
            If node.Kind = "NameExpr" Then
                node.ValueType = locals.Lookup(node.Text, node.Span)
                Return node.ValueType
            End If
            If node.Kind = "MemberExpr" Then
                node.ValueType = Me.CheckMember(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "IndexExpr" Then
                node.ValueType = Me.CheckIndex(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "NewExpr" Then
                node.ValueType = Me.CheckCreation(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "NewArrayExpr" Then
                Dim elementType = Me.CanonicalType(node.Text, node.Span)
                If IsArrayType(elementType) Then
                    CompilerSyntax.Fail(node.Span, "Only one-dimensional arrays are supported.")
                End If
                Me.RequireAssignable("Integer", Me.CheckValue(node.Left, locals), node.Left.Span, "Array length")
                node.ValueType = elementType & "[]"
                Return node.ValueType
            End If
            If node.Kind = "CastExpr" Then
                Dim targetType = Me.CanonicalType(node.Text, node.Span)
                Dim sourceType = Me.CheckValue(node.Left, locals)
                Dim targetKey = CompilerSyntax.NameKey(targetType)
                Dim sourceKey = CompilerSyntax.NameKey(sourceType)
                If Not Me.Classes.ContainsKey(targetKey) And Not Me.Interfaces.ContainsKey(targetKey) Then
                    CompilerSyntax.Fail(node.Span, "Cannot cast to '" & targetType & "': a cast target must be a class or interface type.")
                End If
                If sourceType <> "Nothing" And Not Me.Classes.ContainsKey(sourceKey) And Not Me.Interfaces.ContainsKey(sourceKey) Then
                    CompilerSyntax.Fail(node.Span, "Cannot cast from '" & sourceType & "'.")
                End If
                If Me.Classes.ContainsKey(sourceKey) And Me.Classes.ContainsKey(targetKey) And Not Me.IsAssignable(sourceType, targetType) And Not Me.IsAssignable(targetType, sourceType) Then
                    CompilerSyntax.Fail(node.Span, "Cannot cast unrelated classes.")
                End If
                node.ValueType = targetType
                Return targetType
            End If
            If node.Kind = "UnaryExpr" Then
                node.ValueType = Me.CheckUnary(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "BinaryExpr" Then
                node.ValueType = Me.CheckBinary(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "CallExpr" Then
                node.ValueType = Me.CheckCall(node, locals)
                Return node.ValueType
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported expression: " & node.Kind)
            Return ""
        End Function

        Private Function CheckUnary(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim operandType = Me.CheckValue(node.Left, locals)
            Dim operation = UCase(node.Text)
            If operation = "NOT" And operandType = "Boolean" Then
                Return "Boolean"
            End If
            If (operation = "+" Or operation = "-") And (IsNumeric(operandType) Or operandType = "Decimal" Or operandType = "Duration") Then
                Return operandType
            End If
            CompilerSyntax.Fail(node.Span, "Operator '" & node.Text & "' does not accept " & operandType & ".")
            Return ""
        End Function

        Private Function CheckBinary(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim leftType = Me.CheckValue(node.Left, locals)
            Dim rightType = Me.CheckValue(node.Right, locals)
            Dim operation = UCase(node.Text)
            If (operation = "AND" Or operation = "OR") And leftType = "Boolean" And rightType = "Boolean" Then
                Return "Boolean"
            End If
            If operation = "&" And leftType = "String" And rightType = "String" Then
                Return "String"
            End If
            If (operation = "+" Or operation = "-") And leftType = "DateTime" And rightType = "Duration" Then
                Return "DateTime"
            End If
            If operation = "+" And leftType = "Duration" And rightType = "DateTime" Then
                Return "DateTime"
            End If
            If (operation = "-" And leftType = "DateTime" And rightType = "DateTime") Or ((operation = "+" Or operation = "-") And leftType = "Duration" And rightType = "Duration") Then
                Return "Duration"
            End If
            ' The other numeric built-ins and timeouts still accept just Integer and Double.
            If (leftType = "Decimal" And (rightType = "Decimal" Or rightType = "Integer")) Or (leftType = "Integer" And rightType = "Decimal") Then
                If operation = "+" Or operation = "-" Or operation = "*" Or operation = "/" Then
                    Return "Decimal"
                End If
                If operation = "<" Or operation = "<=" Or operation = ">" Or operation = ">=" Then
                    Return "Boolean"
                End If
            End If
            If (operation = "+" Or operation = "-" Or operation = "*") And IsNumeric(leftType) And IsNumeric(rightType) Then
                If leftType = "Double" Or rightType = "Double" Then
                    Return "Double"
                End If
                Return "Integer"
            End If
            If operation = "/" And IsNumeric(leftType) And IsNumeric(rightType) Then
                Return "Double"
            End If
            If (operation = "\" Or operation = "MOD") And leftType = "Integer" And rightType = "Integer" Then
                Return "Integer"
            End If
            If (operation = "=" Or operation = "<>") And (Me.IsAssignable(leftType, rightType) Or Me.IsAssignable(rightType, leftType)) Then
                Return "Boolean"
            End If
            If operation = "<" Or operation = "<=" Or operation = ">" Or operation = ">=" Then
                If (IsNumeric(leftType) And IsNumeric(rightType)) Or (leftType = rightType And (leftType = "String" Or leftType = "DateTime" Or leftType = "Duration")) Then
                    Return "Boolean"
                End If
            End If
            CompilerSyntax.Fail(node.Span, "Operator '" & node.Text & "' does not accept " & leftType & " and " & rightType & ".")
            Return ""
        End Function

        Private Sub RequireCount(node As CompilerSyntax.Expression, count As Integer)
            If node.Arguments.Count <> count Then
                CompilerSyntax.Fail(node.Span, "'" & node.Text & "' expects " & ToStr(count) & " arguments, but received " & ToStr(node.Arguments.Count) & ".")
            End If
        End Sub

        Private Sub CheckRoutineArguments(node As CompilerSyntax.Expression, routine As CompilerSyntax.Routine, locals As Scope, receiver As CompilerSyntax.Expression)
            If node.TypeArguments <> Nothing Then
                CompilerSyntax.Fail(node.Span, "Explicit generic arguments require a generic routine or method.")
            End If
            Dim offset = 0
            If receiver <> Nothing Then
                offset = 1
            End If
            Dim minimum = CompilerApi.MinimumArguments(routine) - offset
            If node.Arguments.Count < minimum Or node.Arguments.Count > routine.Parameters.Count - offset Then
                Me.RequireCount(node, routine.Parameters.Count - offset)
            End If
            If receiver <> Nothing Then
                Dim first = routine.Parameters[0]
                Me.RequireAssignable(Me.CanonicalType(first.TypeName, first.Span), Me.CheckValue(receiver, locals), receiver.Span, "Receiver of '" & routine.Name & "'")
            End If
            Dim closure = node.Kind = "NewExpr" And InStr(node.Text, CompilerSyntax.ClosureClassPrefix) > 0
            For index As Integer = 0 To node.Arguments.Count - 1
                Dim argument = node.Arguments[index]
                Dim parameter = routine.Parameters[index + offset]
                Dim subject = "Argument '" & parameter.Name & "' of '" & routine.Name & "'"
                If closure Then
                    subject = "Closure capture '" & parameter.Name & "'"
                End If
                Me.RequireAssignable(Me.CanonicalType(parameter.TypeName, parameter.Span), Me.CheckValue(argument, locals), argument.Span, subject)
            Next index
        End Sub

        Private Function CollectionSignature(receiverType As String, memberName As String) As String
            Dim definition = TypeDefinition(receiverType)
            Dim operation = CompilerSyntax.NameKey(memberName)
            If definition = "List" Then
                Dim elementType = Me.CheckedTypeArguments(receiverType)[0]
                If operation = "ADD" Or operation = "APPEND" Then
                    Return "Void|" & elementType
                End If
                If operation = "INSERT" Then
                    Return "Void|Integer|" & elementType
                End If
                If operation = "REMOVEAT" Then
                    Return "Void|Integer"
                End If
                If operation = "REMOVE" Or operation = "CONTAINS" Then
                    Return "Boolean|" & elementType
                End If
                If operation = "INDEXOF" Then
                    Return "Integer|" & elementType
                End If
                If operation = "CLEAR" Then
                    Return "Void"
                End If
                If operation = "TOARRAY" Then
                    Return elementType & "[]"
                End If
            End If
            If definition = "Dictionary" Then
                Dim arguments = Me.CheckedTypeArguments(receiverType)
                Dim keyType = arguments[0]
                Dim itemType = arguments[1]
                If operation = "ADD" Then
                    Return "Void|" & keyType & "|" & itemType
                End If
                If operation = "CONTAINSKEY" Or operation = "REMOVE" Then
                    Return "Boolean|" & keyType
                End If
                If operation = "CLEAR" Then
                    Return "Void"
                End If
                If operation = "KEYS" Then
                    Return keyType & "[]"
                End If
                If operation = "VALUES" Then
                    Return itemType & "[]"
                End If
            End If
            Return ""
        End Function

        Private Function CheckCollectionCall(node As CompilerSyntax.Expression, signatureText As String, locals As Scope) As String
            If node.TypeArguments <> Nothing Then
                CompilerSyntax.Fail(node.Span, "Explicit generic arguments require a generic routine or method.")
            End If
            If Not Me.ParsedCollectionSignatures.ContainsKey(signatureText) Then
                Me.ParsedCollectionSignatures.Add(signatureText, Split(signatureText, "|"))
            End If
            Dim signature = Me.ParsedCollectionSignatures[signatureText]
            Me.RequireCount(node, Len(signature) - 1)
            For index As Integer = 0 To node.Arguments.Count - 1
                Dim argument = node.Arguments[index]
                Me.RequireAssignable(signature[index + 1], Me.CheckValue(argument, locals), argument.Span, "Collection argument " & ToStr(index + 1))
            Next index
            Return signature[0]
        End Function
        Private Function CheckMemberCall(node As CompilerSyntax.Expression, member As CompilerSyntax.Expression, locals As Scope) As String
            Dim receiverType = Me.CheckReceiverType(member.Left, locals)
            Dim typeKey = CompilerSyntax.NameKey(receiverType)
            Dim nameKey = CompilerSyntax.NameKey(member.Text)
            If Me.GenericContext <> Nothing Then
                Dim templateOwner = Me.GenericMethodOwner(receiverType, member.Text)
                If templateOwner <> "" Then
                    Me.GenericContext.SpecializeMethodCall(node, templateOwner, Me.ArgumentTypes(node, locals, Nothing))
                    Return Me.CheckMemberCall(node, member, locals)
                End If
            End If
            Dim resolved = Me.ResolveReferenceMember(receiverType, member.Text)
            If resolved <> Nothing Then
                Dim declaration = resolved.Declaration
                If declaration.Method = Nothing Or nameKey = "NEW" Then
                    CompilerSyntax.Fail(member.Span, "Member '" & member.Text & "' is not a callable method.")
                End If
                Me.CheckResolvedAccess(resolved, member.Span)
                If member.Left.Kind = "BaseExpr" And declaration.Method.VirtualKind = 3 Then
                    CompilerSyntax.Fail(member.Span, "Cannot call an abstract base member.")
                End If
                Me.CheckRoutineArguments(node, declaration.Method, locals, Nothing)
                Return Me.RoutineType(declaration.Method)
            End If
            If member.Left.Kind = "BaseExpr" Then
                CompilerSyntax.Fail(member.Span, "Unknown base method '" & member.Text & "'.")
            End If
            If Me.Records.ContainsKey(typeKey) Then
                If Me.FindRecordField(Me.Records[typeKey], member.Text) <> Nothing Then
                    CompilerSyntax.Fail(member.Span, "Record field '" & member.Text & "' is not a method.")
                End If
            End If
            Dim signature = Me.CollectionSignature(receiverType, member.Text)
            If signature <> "" Then
                Return Me.CheckCollectionCall(node, signature, locals)
            End If
            If CompilerNative.HasMethod(receiverType, member.Text) Or receiverType = "MCPServer" Or receiverType = "InferenceConversation" Or receiverType = "InferenceStream" Or receiverType = "MapView" Or receiverType = "MapLayer" Then
                Return Me.CheckNativeMethod(node, member, receiverType, locals)
            End If
            Dim definition = TypeDefinition(receiverType)
            Dim propertyMember = (IsArrayType(receiverType) And nameKey = "LENGTH") Or ((definition = "List" Or definition = "Dictionary") And (nameKey = "COUNT" Or nameKey = "LENGTH"))
            propertyMember = propertyMember Or (definition = "KeyValuePair" And (nameKey = "KEY" Or nameKey = "VALUE"))
            propertyMember = propertyMember Or (receiverType = "Exception" And (nameKey = "MESSAGE" Or nameKey = "SOURCE" Or nameKey = "LINE" Or nameKey = "COLUMN"))
            propertyMember = propertyMember Or (receiverType = "BinaryData" And (nameKey = "LENGTH" Or nameKey = "BASE64" Or nameKey = "MIMETYPE"))
            propertyMember = propertyMember Or CompilerNative.PropertyType(receiverType, member.Text) <> ""
            If propertyMember Then
                CompilerSyntax.Fail(member.Span, "Member '" & member.Text & "' is not a method.")
            End If
            Dim localName = Me.CurrentModulePrefix & member.Text
            Dim localKey = CompilerSyntax.NameKey(localName)
            If Me.GenericContext <> Nothing And Me.GenericContext.HasRoutine(localName) Then
                Me.GenericContext.SpecializeRoutineCall(node, localName, Me.ArgumentTypes(node, locals, member.Left), True)
                Return Me.CheckMemberCall(node, member, locals)
            End If
            If Me.Routines.ContainsKey(localKey) Then
                Dim routine = Me.Routines[localKey]
                Me.CheckRoutineArguments(node, routine, locals, member.Left)
                node.BoundRoutine = routine.Name
                node.ForceBuiltin = False
                Return Me.RoutineType(routine)
            End If
            Dim builtinName = member.Text
            If Not Me.HasBuiltin(builtinName) And IsArrayType(receiverType) Then
                builtinName = "Array" & builtinName
            End If
            If Me.HasBuiltin(builtinName) Then
                node.BoundRoutine = builtinName
                node.ForceBuiltin = True
                Return Me.CheckBuiltinCall(node, builtinName, locals, member.Left)
            End If
            CompilerSyntax.Fail(member.Span, "Type '" & receiverType & "' has no supported method '" & member.Text & "'.")
            Return ""
        End Function

        Private Function NativeArguments(node As CompilerSyntax.Expression, locals As Scope) As List(Of String)
            Dim types = New List(Of String)()
            For Each argument In node.Arguments
                types.Add(Me.CheckValue(argument, locals))
            Next argument
            Return types
        End Function

        Private Function IsEntity(typeName As String) As Boolean
            Dim key = CompilerSyntax.NameKey(typeName)
            Return Me.Classes.ContainsKey(key) Or Me.Records.ContainsKey(key)
        End Function

        Private Function CheckNativeMethod(node As CompilerSyntax.Expression, member As CompilerSyntax.Expression, receiverType As String, locals As Scope) As String
            Dim types = Me.NativeArguments(node, locals)
            Dim target = ""
            Dim entity = False
            Dim firstReference = False
            Dim rowEntity = False
            Dim enumType = False
            If node.TypeArguments <> Nothing Then
                If node.TypeArguments.Count <> 1 Then
                    CompilerSyntax.Fail(node.Span, "Native method expects at most one type argument.")
                End If
                target = Me.CanonicalType(node.TypeArguments[0], node.Span)
                Dim mappedType = target
                Dim operation = CompilerSyntax.NameKey(member.Text)
                If operation = "SELECT" Or operation = "QUERYSQL" Then
                    mappedType = CompilerNative.SequenceElementType(target)
                End If
                entity = Me.IsEntity(mappedType)
                enumType = Me.Enums.ContainsKey(CompilerSyntax.NameKey(mappedType))
                node.BoundMethodName = member.Text & "(Of " & target & ")"
            End If
            If types.Count > 0 Then
                Dim firstKey = CompilerSyntax.NameKey(types[0])
                firstReference = Me.Classes.ContainsKey(firstKey) Or Me.Interfaces.ContainsKey(firstKey)
                If types.Count > 1 Then
                    Dim row = types[1]
                    If CompilerSyntax.NameKey(member.Text) = "INSERTMANY" Then
                        row = CompilerNative.SequenceElementType(row)
                    End If
                    rowEntity = Me.IsEntity(row)
                End If
                If target = "" Then
                    enumType = Me.Enums.ContainsKey(firstKey)
                End If
            End If
            Return CompilerNative.CheckCall(receiverType, member.Text, types, target, entity, firstReference, rowEntity, enumType, node.Span)
        End Function

        Private Function CheckCall(node As CompilerSyntax.Expression, locals As Scope) As String
            node.BoundRoutine = ""
            node.ForceBuiltin = False
            Dim callee = node.Left
            If callee <> Nothing Then
                If callee.Kind = "MemberExpr" Then
                    Return Me.CheckMemberCall(node, callee, locals)
                End If
                node.Text = callee.Text
                node.ForceBuiltin = callee.Kind = "BuiltinNameExpr"
            End If
            Dim key = CompilerSyntax.NameKey(node.Text)
            If Me.GenericContext <> Nothing And Not node.ForceBuiltin And Me.GenericContext.HasRoutine(node.Text) Then
                Me.GenericContext.SpecializeRoutineCall(node, node.Text, Me.ArgumentTypes(node, locals, Nothing), False)
                Return Me.CheckCall(node, locals)
            End If
            If Not node.ForceBuiltin And Me.Routines.ContainsKey(key) Then
                Dim routine = Me.Routines[key]
                Me.CheckRoutineArguments(node, routine, locals, Nothing)
                Return Me.RoutineType(routine)
            End If
            If Not Me.Builtins.HasRoutine(node.Text) Or (Not node.ForceBuiltin And InStr(node.Text, ".") > 0) Then
                CompilerSyntax.Fail(node.Span, "Unknown or unsupported routine '" & node.Text & "'.")
            End If
            Return Me.CheckBuiltinCall(node, node.Text, locals, Nothing)
        End Function

        Private Sub ValidateJsonType(typeName As String, span As CompilerSyntax.SourceLocation)
            If IsScalar(typeName) Or typeName = "DateTime" Or typeName = "Duration" Or typeName = "Nothing" Or typeName = "JsonValue" Then
                Return
            End If
            Dim key = CompilerSyntax.NameKey(typeName)
            If Me.Classes.ContainsKey(key) Or Me.Interfaces.ContainsKey(key) Or Me.Records.ContainsKey(key) Or Me.Enums.ContainsKey(key) Then
                Return
            End If
            If IsArrayType(typeName) Then
                Me.ValidateJsonType(Left(typeName, Len(typeName) - 2), span)
                Return
            End If
            Dim definition = TypeDefinition(typeName)
            If definition = "List" Or definition = "Dictionary" Then
                Dim arguments = Me.CheckedTypeArguments(typeName)
                If definition = "Dictionary" And arguments[0] <> "String" Then
                    CompilerSyntax.Fail(span, "JSON object dictionaries require String keys.")
                End If
                Me.ValidateJsonType(arguments[arguments.Length - 1], span)
                Return
            End If
            CompilerSyntax.Fail(span, "Type '" & typeName & "' cannot be mapped to JSON.")
        End Sub

        ' A callback is checked against the nominal interface after AddressOf or closure lowering.
        Private Function CheckArrayCallback(name As String, types As String[], span As CompilerSyntax.SourceLocation) As String
            If types.Length <> 2 Or Not IsArrayType(types[0]) Then
                CompilerSyntax.Fail(span, "'" & name & "' expects an array and a delegate.")
            End If
            Dim element = Left(types[0], Len(types[0]) - 2)
            Dim key = CompilerSyntax.NameKey(types[1])
            Dim method As CompilerSyntax.Routine
            If Me.Interfaces.ContainsKey(key) Then
                Dim contract = Me.Interfaces[key]
                If contract.Members.Count = 1 And contract.BaseInterfaces.Count = 0 And contract.TypeParameters = Nothing Then
                    method = contract.Members[0].Method
                End If
            End If
            If method = Nothing Or CompilerSyntax.NameKey(method.Name) <> "INVOKE" Or method.TypeParameters <> Nothing Or method.ReturnType = "" Or method.Parameters.Count <> 1 Or Me.CanonicalType(method.Parameters[0].TypeName, span) <> element Then
                CompilerSyntax.Fail(span, "'" & name & "' requires a delegate taking exactly one " & element & " argument.")
            End If
            Dim result = Me.RoutineType(method)
            Dim operation = CompilerSyntax.NameKey(name)
            If operation = "ARRAYMAP" Then
                If IsArrayType(result) Then
                    CompilerSyntax.Fail(span, "'" & name & "' cannot map to an array element of type " & result & ".")
                End If
                Return result & "[]"
            End If
            If result <> "Boolean" Then
                CompilerSyntax.Fail(span, "'" & name & "' requires a Boolean predicate.")
            End If
            If operation = "ARRAYFILTER" Then
                Return types[0]
            End If
            Return "Boolean"
        End Function

        Private Function CheckBuiltinCall(node As CompilerSyntax.Expression, name As String, locals As Scope, receiver As CompilerSyntax.Expression) As String
            Dim key = CompilerSyntax.NameKey(name)
            If key = "RUNPROGRAM" And Me.CurrentModulePrefix <> "" Then
                CompilerSyntax.Fail(node.Span, "Only a program can use RunProgram, but '" & Left(Me.CurrentModulePrefix, Len(Me.CurrentModulePrefix) - 1) & "' is a module. Call it in the program and pass the result to the module.")
            ElseIf key = "SETENVIRONMENT" And Me.CurrentModulePrefix <> "" Then
                CompilerSyntax.Fail(node.Span, "Only a program can use SetEnvironment, but '" & Left(Me.CurrentModulePrefix, Len(Me.CurrentModulePrefix) - 1) & "' is a module. Set it in the program before calling the module.")
            End If
            Dim argumentTypes = Me.ArgumentTypes(node, locals, receiver)
            If key = "JSONSERIALIZE" Or key = "JSONDESERIALIZE" Then
                If argumentTypes.Length <> 1 Then
                    CompilerSyntax.Fail(node.Span, name & " expects one argument.")
                End If
                If key = "JSONSERIALIZE" Then
                    If node.TypeArguments <> Nothing Then
                        CompilerSyntax.Fail(node.Span, "JsonSerialize does not take type arguments.")
                    End If
                    Me.ValidateJsonType(argumentTypes[0], node.Span)
                    node.BoundRoutine = "JsonSerialize"
                    node.ForceBuiltin = True
                    Return "String"
                End If
                If node.TypeArguments = Nothing Or node.TypeArguments.Count <> 1 Then
                    CompilerSyntax.Fail(node.Span, "JsonDeserialize requires one explicit type argument (Of T).")
                End If
                If argumentTypes[0] <> "String" And argumentTypes[0] <> "JsonValue" Then
                    CompilerSyntax.Fail(node.Span, "JsonDeserialize expects String or JsonValue.")
                End If
                Dim targetType = Me.CanonicalType(node.TypeArguments[0], node.Span)
                Me.ValidateJsonType(targetType, node.Span)
                node.BoundRoutine = "JsonDeserialize(Of " & targetType & ")"
                node.ForceBuiltin = True
                Return targetType
            End If
            If node.TypeArguments <> Nothing Then
                CompilerSyntax.Fail(node.Span, "Explicit generic arguments require a generic routine or method.")
            End If
            If CompilerLibrary.IsArrayCallback(key) Then
                Return Me.CheckArrayCallback(name, argumentTypes, node.Span)
            End If
            Dim enumArgument = False
            Dim elementAssignable = False
            If argumentTypes.Length > 0 Then
                enumArgument = Me.Enums.ContainsKey(CompilerSyntax.NameKey(argumentTypes[0]))
                If argumentTypes.Length > 1 And IsArrayType(argumentTypes[0]) Then
                    Dim element = Left(argumentTypes[0], Len(argumentTypes[0]) - 2)
                    elementAssignable = Me.IsAssignable(element, argumentTypes[argumentTypes.Length - 1])
                End If
            End If
            Return Me.Builtins.CheckRoutine(name, argumentTypes, enumArgument, elementAssignable, node.Span)
        End Function

        Private Function ArgumentTypes(node As CompilerSyntax.Expression, locals As Scope, receiver As CompilerSyntax.Expression) As String[]
            Dim types = New List(Of String)()
            If receiver <> Nothing Then
                types.Add(Me.CheckValue(receiver, locals))
            End If
            For Each argument In node.Arguments
                types.Add(Me.CheckValue(argument, locals))
            Next argument
            Return types.ToArray()
        End Function

        Private Function GenericMethodOwner(receiverType As String, methodName As String) As String
            If Me.GenericContext.HasMethod(receiverType, methodName) Then
                Return receiverType
            End If
            Dim key = CompilerSyntax.NameKey(receiverType)
            If Me.Classes.ContainsKey(key) Then
                Dim owner = Me.Classes[key]
                If owner.BaseTypeName <> "" Then
                    Return Me.GenericMethodOwner(owner.BaseTypeName, methodName)
                End If
            End If
            If Me.Interfaces.ContainsKey(key) Then
                For Each parent In Me.Interfaces[key].BaseInterfaces
                    Dim ownerName = Me.GenericMethodOwner(parent, methodName)
                    If ownerName <> "" Then
                        Return ownerName
                    End If
                Next parent
            End If
            Return ""
        End Function
    End Class

    Sub CheckProgram(tree As CompilerSyntax.ProgramTree)
        Dim context = New CompilerGeneric.Context(tree)
        If Not context.HasTemplates Then
            Dim ordinaryChecker = New Checker()
            ordinaryChecker.Check(tree)
            Return
        End If
        context.Prepare()
        While True
            context.Refresh()
            Dim checker = New Checker()
            checker.SetGenericContext(context)
            Try
                checker.Check(tree)
                Return
            Catch errorValue
                If Not context.Pending Or errorValue.Message <> "Compiler generic expansion pending." Then
                    Throw
                End If
            End Try
        End While
    End Sub
End Module
