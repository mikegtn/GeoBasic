' Close generic declarations and bind generic call sites before emission.
Module CompilerGeneric
    Import CompilerSyntax
    Import CompilerApi

    Function Definition(name As String) As String
        Dim opening = InStr(UCase(name), "(OF ")
        If opening = 0 Then
            Return name
        End If
        Return Left(name, opening - 1)
    End Function

    Function Arguments(name As String) As String[]
        Dim values = New List(Of String)()
        Dim opening = InStr(UCase(name), "(OF ")
        If opening = 0 Or Right(name, 1) <> ")" Then
            Return values.ToArray()
        End If
        Dim start = opening + 4
        Dim depth = 0
        For index As Integer = start To Len(name) - 1
            Dim character = Mid(name, index, 1)
            If character = "(" Then
                depth = depth + 1
            Else
                If character = ")" Then
                    depth = depth - 1
                Else
                    If character = "," And depth = 0 Then
                        values.Add(Trim(Mid(name, start, index - start)))
                        start = index + 1
                    End If
                End If
            End If
        Next index
        values.Add(Trim(Mid(name, start, Len(name) - start)))
        Return values.ToArray()
    End Function

    Function ClosedName(name As String, types As String[]) As String
        Return name & "(Of " & Join(types, ",") & ")"
    End Function

    Function ClassMemberName(member As CompilerSyntax.ClassMember) As String
        If member.Field <> Nothing Then
            Return member.Field.Name
        End If
        If member.PropertyMember <> Nothing Then
            Return member.PropertyMember.Name
        End If
        Return member.Method.Name
    End Function

    Class ConstraintCheck
        Public Argument As String
        Public Requirements As List(Of String)
        Public Span As CompilerSyntax.SourceLocation

        Public Sub New(argument As String, requirements As List(Of String), span As CompilerSyntax.SourceLocation)
            Me.Argument = argument
            Me.Requirements = requirements
            Me.Span = span
        End Sub
    End Class

    Class MethodTemplate
        Public OwnerName As String
        Public OwnerClass As CompilerSyntax.ClassDeclaration
        Public OwnerInterface As CompilerSyntax.InterfaceDeclaration
        Public Routine As CompilerSyntax.Routine
        Public Bindings As Dictionary(Of String,String)
        Public Instances As Dictionary(Of String,Boolean)
        Public Links As List(Of MethodTemplate)

        Public Sub New(ownerName As String, routine As CompilerSyntax.Routine, bindings As Dictionary(Of String,String))
            Me.OwnerName = ownerName
            Me.Routine = routine
            Me.Bindings = bindings
            Me.Instances = New Dictionary(Of String,Boolean)()
            Me.Links = New List(Of MethodTemplate)()
        End Sub
    End Class

    Class OpenMember
        Public Owner As String
        Public Declaration As CompilerSyntax.ClassMember
        Public Template As MethodTemplate

        Public Sub New(owner As String, member As CompilerSyntax.ClassMember, template As MethodTemplate)
            Me.Owner = owner
            Me.Declaration = member
            Me.Template = template
        End Sub

        Public Function Name() As String
            Return ClassMemberName(Me.Declaration)
        End Function

        Public Function Access() As Integer
            If Me.Declaration.Method <> Nothing Then
                Return Me.Declaration.Method.Access
            End If
            If Me.Declaration.Field <> Nothing Then
                Return Me.Declaration.Field.Access
            End If
            Return Me.Declaration.PropertyMember.Access
        End Function

        Public Function VirtualKind() As Integer
            If Me.Declaration.Method <> Nothing Then
                Return Me.Declaration.Method.VirtualKind
            End If
            If Me.Declaration.Field <> Nothing Then
                Return Me.Declaration.Field.VirtualKind
            End If
            Return Me.Declaration.PropertyMember.VirtualKind
        End Function

        Public Function Span() As CompilerSyntax.SourceLocation
            If Me.Declaration.Method <> Nothing Then
                Return Me.Declaration.Method.Span
            End If
            If Me.Declaration.Field <> Nothing Then
                Return Me.Declaration.Field.Span
            End If
            Return Me.Declaration.PropertyMember.Span
        End Function
    End Class

    Class MethodRequest
        Public Template As MethodTemplate
        Public Types As String[]
        Public Span As CompilerSyntax.SourceLocation

        Public Sub New(template As MethodTemplate, types As String[], span As CompilerSyntax.SourceLocation)
            Me.Template = template
            Me.Types = types
            Me.Span = span
        End Sub
    End Class

    Class Context
        Private Tree As CompilerSyntax.ProgramTree
        Public HasTemplates As Boolean
        Public Pending As Boolean
        Public Constraints As List(Of ConstraintCheck)
        Private TypeNames As Dictionary(Of String,String)
        Private ClassTemplates As Dictionary(Of String,CompilerSyntax.ClassDeclaration)
        Private InterfaceTemplates As Dictionary(Of String,CompilerSyntax.InterfaceDeclaration)
        Private RoutineTemplates As Dictionary(Of String,CompilerSyntax.Routine)
        Private ClassInstances As Dictionary(Of String,String)
        Private InterfaceInstances As Dictionary(Of String,String)
        Private RoutineInstances As Dictionary(Of String,String)
        Private OrdinaryClasses As List(Of CompilerSyntax.ClassDeclaration)
        Private OrdinaryInterfaces As List(Of CompilerSyntax.InterfaceDeclaration)
        Private OrdinaryRoutines As List(Of CompilerSyntax.Routine)
        Private GeneratedClasses As List(Of CompilerSyntax.ClassDeclaration)
        Private GeneratedInterfaces As List(Of CompilerSyntax.InterfaceDeclaration)
        Private GeneratedRoutines As List(Of CompilerSyntax.Routine)
        Private Methods As List(Of MethodTemplate)
        Private MethodTemplates As Dictionary(Of String,MethodTemplate)
        Private MethodCount As Integer
        Private MethodRequests As List(Of MethodRequest)

        Public Sub New(tree As CompilerSyntax.ProgramTree)
            Me.Tree = tree
            Me.Constraints = New List(Of ConstraintCheck)()
            Me.TypeNames = New Dictionary(Of String,String)()
            Me.ClassTemplates = New Dictionary(Of String,CompilerSyntax.ClassDeclaration)()
            Me.InterfaceTemplates = New Dictionary(Of String,CompilerSyntax.InterfaceDeclaration)()
            Me.RoutineTemplates = New Dictionary(Of String,CompilerSyntax.Routine)()
            Me.ClassInstances = New Dictionary(Of String,String)()
            Me.InterfaceInstances = New Dictionary(Of String,String)()
            Me.RoutineInstances = New Dictionary(Of String,String)()
            Me.OrdinaryClasses = New List(Of CompilerSyntax.ClassDeclaration)()
            Me.OrdinaryInterfaces = New List(Of CompilerSyntax.InterfaceDeclaration)()
            Me.OrdinaryRoutines = New List(Of CompilerSyntax.Routine)()
            Me.GeneratedClasses = New List(Of CompilerSyntax.ClassDeclaration)()
            Me.GeneratedInterfaces = New List(Of CompilerSyntax.InterfaceDeclaration)()
            Me.GeneratedRoutines = New List(Of CompilerSyntax.Routine)()
            Me.Methods = New List(Of MethodTemplate)()
            Me.MethodTemplates = New Dictionary(Of String,MethodTemplate)()
            Me.MethodRequests = New List(Of MethodRequest)()
            For Each builtin In Split("Integer|Double|Boolean|String|String?|DateTime|Duration|Integer?|CsvTable|JsonValue|Exception|HttpResponse|BinaryData|List|Dictionary|KeyValuePair|API|MCPServer|MCPTool|MCPPrompt|MCPResource|InferenceConversation|InferenceStream|MapView|MapLayer|UIWindow|UIElement|UIEvent|UICanvas|Database|DBQuery|DBValue|DBExpr|DBColumn|DBTable|DBMigration|DBWindow", "|")
                Me.TypeNames.Add(CompilerSyntax.NameKey(builtin), builtin)
            Next builtin
            For Each item In tree.Classes
                Me.RegisterType(item.Name, item.Span)
                If item.TypeParameters <> Nothing Then
                    Me.HasTemplates = True
                    Me.ClassTemplates.Add(CompilerSyntax.NameKey(item.Name), item)
                End If
                For Each member In item.Members
                    If member.Method <> Nothing And member.Method.TypeParameters <> Nothing Then
                        Me.HasTemplates = True
                    End If
                Next member
            Next item
            For Each item In tree.Interfaces
                Me.RegisterType(item.Name, item.Span)
                If item.TypeParameters <> Nothing Then
                    Me.HasTemplates = True
                    Me.InterfaceTemplates.Add(CompilerSyntax.NameKey(item.Name), item)
                End If
                For Each member In item.Members
                    If member.Method <> Nothing And member.Method.TypeParameters <> Nothing Then
                        Me.HasTemplates = True
                    End If
                Next member
            Next item
            For Each item In tree.Records
                Me.RegisterType(item.Name, item.Span)
            Next item
            For Each item In tree.Enums
                Me.RegisterType(item.Name, item.Span)
            Next item
            Dim names = New Dictionary(Of String,Boolean)()
            For Each routine In tree.Routines
                Dim key = CompilerSyntax.NameKey(routine.Name)
                If names.ContainsKey(key) Then
                    CompilerSyntax.Fail(routine.Span, "Duplicate routine '" & routine.Name & "'.")
                End If
                names.Add(key, True)
                If routine.TypeParameters <> Nothing Then
                    Me.HasTemplates = True
                    Me.RoutineTemplates.Add(key, routine)
                End If
            Next routine
            For Each item In tree.Classes
                Me.ValidateConstraintNames(item.TypeParameters, item.TypeConstraints, Nothing, item.Span)
                For Each member In item.Members
                    If member.Method <> Nothing Then
                        Me.ValidateConstraintNames(member.Method.TypeParameters, member.Method.TypeConstraints, item.TypeParameters, member.Method.Span)
                    End If
                Next member
            Next item
            For Each item In tree.Interfaces
                Me.ValidateConstraintNames(item.TypeParameters, item.TypeConstraints, Nothing, item.Span)
                For Each member In item.Members
                    If member.Method <> Nothing Then
                        Me.ValidateConstraintNames(member.Method.TypeParameters, member.Method.TypeConstraints, item.TypeParameters, member.Method.Span)
                    End If
                Next member
            Next item
            For Each routine In tree.Routines
                Me.ValidateConstraintNames(routine.TypeParameters, routine.TypeConstraints, Nothing, routine.Span)
            Next routine
        End Sub

        Private Sub RegisterType(name As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(name)
            If key = "VOID" Or key = "NOTHING" Then
                CompilerSyntax.Fail(span, "Type '" & name & "' conflicts with a built-in type.")
            End If
            If Me.TypeNames.ContainsKey(key) Then
                CompilerSyntax.Fail(span, "Duplicate or reserved generic type '" & name & "'.")
            End If
            Me.TypeNames.Add(key, name)
        End Sub

        Private Sub ValidateConstraintNames(parameters As List(Of String), constraints As Dictionary(Of String,List(Of String)), outerParameters As List(Of String), span As CompilerSyntax.SourceLocation)
            If constraints = Nothing Then
                Return
            End If
            Dim available = New List(Of String)()
            Dim own = New List(Of String)()
            If outerParameters <> Nothing Then
                For Each parameter In outerParameters
                    available.Add(CompilerSyntax.NameKey(parameter))
                Next parameter
            End If
            If parameters <> Nothing Then
                For Each parameter In parameters
                    own.Add(CompilerSyntax.NameKey(parameter))
                    available.Add(CompilerSyntax.NameKey(parameter))
                Next parameter
            End If
            For Each constraint In constraints
                If Not own.Contains(CompilerSyntax.NameKey(constraint.Key)) Then
                    CompilerSyntax.Fail(span, "Constraint for unknown type parameter '" & constraint.Key & "'.")
                End If
                For Each requirement In constraint.Value
                    Dim marker = CompilerSyntax.NameKey(requirement)
                    If marker <> "CLASS" And marker <> "STRUCTURE" And marker <> "NEW" Then
                        Me.ValidateConstraintType(requirement, available, span)
                    End If
                Next requirement
            Next constraint
        End Sub

        Private Sub ValidateConstraintType(name As String, available As List(Of String), span As CompilerSyntax.SourceLocation)
            If Right(name, 2) = "[]" Then
                Me.ValidateConstraintType(Left(name, Len(name) - 2), available, span)
                Return
            End If
            If Right(name, 1) = "?" Then
                Me.ValidateConstraintType(Left(name, Len(name) - 1), available, span)
                Return
            End If
            Dim typeDefinition = Definition(name)
            Dim key = CompilerSyntax.NameKey(typeDefinition)
            If typeDefinition <> name Then
                Dim expected = -1
                If key = "LIST" Then
                    expected = 1
                End If
                If key = "DICTIONARY" Or key = "KEYVALUEPAIR" Then
                    expected = 2
                End If
                If Me.ClassTemplates.ContainsKey(key) Then
                    expected = Me.ClassTemplates[key].TypeParameters.Count
                End If
                If Me.InterfaceTemplates.ContainsKey(key) Then
                    expected = Me.InterfaceTemplates[key].TypeParameters.Count
                End If
                Dim arguments = Arguments(name)
                If expected <> Len(arguments) Then
                    CompilerSyntax.Fail(span, "Invalid generic constraint type '" & name & "'.")
                End If
                For Each argument In arguments
                    Me.ValidateConstraintType(argument, available, span)
                Next argument
                Return
            End If
            If Not available.Contains(key) And (Not Me.TypeNames.ContainsKey(key) Or Me.ClassTemplates.ContainsKey(key) Or Me.InterfaceTemplates.ContainsKey(key) Or key = "LIST" Or key = "DICTIONARY" Or key = "KEYVALUEPAIR") Then
                CompilerSyntax.Fail(span, "Unknown or incomplete constraint type '" & name & "'.")
            End If
        End Sub

        Public Function HasRoutine(name As String) As Boolean
            Return Me.RoutineTemplates.ContainsKey(CompilerSyntax.NameKey(name))
        End Function

        Public Function HasClass(name As String) As Boolean
            Return Me.ClassTemplates.ContainsKey(CompilerSyntax.NameKey(name))
        End Function

        Public Function HasMethod(ownerName As String, name As String) As Boolean
            Return Me.MethodTemplates.ContainsKey(CompilerSyntax.NameKey(ownerName) & "|" & CompilerSyntax.NameKey(name))
        End Function

        Private Sub CheckLimit(name As String, span As CompilerSyntax.SourceLocation)
            If Len(name) > 8192 Or Me.ClassInstances.Count + Me.InterfaceInstances.Count + Me.RoutineInstances.Count + Me.MethodCount >= 512 Then
                CompilerSyntax.Fail(span, "Generic specialization limit exceeded. Check for recursive instantiation with changing type arguments.")
            End If
        End Sub

        Private Function Bind(name As String, parameters As List(Of String), types As String[], span As CompilerSyntax.SourceLocation) As Dictionary(Of String,String)
            If parameters.Count <> Len(types) Then
                CompilerSyntax.Fail(span, "Generic declaration '" & name & "' expects " & ToStr(parameters.Count) & " type argument(s), received " & ToStr(Len(types)) & ".")
            End If
            Dim bindings = New Dictionary(Of String,String)()
            For index As Integer = 0 To parameters.Count - 1
                Dim key = CompilerSyntax.NameKey(parameters[index])
                If bindings.ContainsKey(key) Then
                    CompilerSyntax.Fail(span, "Duplicate type parameter '" & parameters[index] & "'.")
                End If
                bindings.Add(key, types[index])
            Next index
            Return bindings
        End Function

        Private Sub AddConstraintChecks(constraints As Dictionary(Of String,List(Of String)), bindings As Dictionary(Of String,String), span As CompilerSyntax.SourceLocation)
            If constraints = Nothing Then
                Return
            End If
            For Each constraint In constraints
                Dim key = CompilerSyntax.NameKey(constraint.Key)
                If Not bindings.ContainsKey(key) Then
                    CompilerSyntax.Fail(span, "Unknown constrained type parameter '" & constraint.Key & "'.")
                End If
                Dim requirements = New List(Of String)()
                For Each requirement In constraint.Value
                    Dim marker = CompilerSyntax.NameKey(requirement)
                    If marker = "CLASS" Or marker = "STRUCTURE" Or marker = "NEW" Then
                        requirements.Add(requirement)
                    Else
                        requirements.Add(Me.TypeName(requirement, span, bindings, True))
                    End If
                Next requirement
                Me.Constraints.Add(New ConstraintCheck(bindings[key], requirements, span))
            Next constraint
        End Sub

        Private Function TypeName(name As String, span As CompilerSyntax.SourceLocation, bindings As Dictionary(Of String,String), strict As Boolean) As String
            If name = "" Then
                Return ""
            End If
            If Right(name, 2) = "[]" Then
                Return Me.TypeName(Left(name, Len(name) - 2), span, bindings, strict) & "[]"
            End If
            If Right(name, 1) = "?" Then
                Return Me.TypeName(Left(name, Len(name) - 1), span, bindings, strict) & "?"
            End If
            Dim key = CompilerSyntax.NameKey(name)
            If bindings.ContainsKey(key) Then
                Return bindings[key]
            End If
            Dim typeDefinition = Definition(name)
            Dim definitionKey = CompilerSyntax.NameKey(typeDefinition)
            If typeDefinition <> name Then
                Dim types = Arguments(name)
                For index As Integer = 0 To Len(types) - 1
                    types[index] = Me.TypeName(types[index], span, bindings, True)
                Next index
                If definitionKey = "LIST" Or definitionKey = "DICTIONARY" Or definitionKey = "KEYVALUEPAIR" Then
                    Dim expected = 2
                    If definitionKey = "LIST" Then
                        expected = 1
                    End If
                    If Len(types) <> expected Then
                        CompilerSyntax.Fail(span, "Incorrect type argument count for '" & typeDefinition & "'.")
                    End If
                    Return ClosedName(Me.TypeNames[definitionKey], types)
                End If
                If Me.ClassTemplates.ContainsKey(definitionKey) Then
                    Return Me.InstantiateClass(Me.ClassTemplates[definitionKey], types, span)
                End If
                If Me.InterfaceTemplates.ContainsKey(definitionKey) Then
                    Return Me.InstantiateInterface(Me.InterfaceTemplates[definitionKey], types, span)
                End If
                CompilerSyntax.Fail(span, "Unknown generic class or interface '" & typeDefinition & "'.")
            End If
            If Me.ClassTemplates.ContainsKey(key) Or Me.InterfaceTemplates.ContainsKey(key) Then
                CompilerSyntax.Fail(span, "Generic class or interface '" & name & "' requires explicit type arguments.")
            End If
            If strict Then
                If Not Me.TypeNames.ContainsKey(key) Or key = "LIST" Or key = "DICTIONARY" Or key = "KEYVALUEPAIR" Then
                    CompilerSyntax.Fail(span, "Unknown or incomplete type '" & name & "'.")
                End If
                Return Me.TypeNames[key]
            End If
            Return name
        End Function

        Private Function InstantiateClass(template As CompilerSyntax.ClassDeclaration, types As String[], span As CompilerSyntax.SourceLocation) As String
            Dim name = ClosedName(template.Name, types)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.ClassInstances.ContainsKey(key) Then
                Return Me.ClassInstances[key]
            End If
            Me.CheckLimit(name, span)
            Dim bindings = Me.Bind(template.Name, template.TypeParameters, types, span)
            Me.ClassInstances.Add(key, name)
            Me.AddConstraintChecks(template.TypeConstraints, bindings, span)
            Me.GeneratedClasses.Add(Me.CloneClass(template, name, bindings))
            Return name
        End Function

        Private Function InstantiateInterface(template As CompilerSyntax.InterfaceDeclaration, types As String[], span As CompilerSyntax.SourceLocation) As String
            Dim name = ClosedName(template.Name, types)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.InterfaceInstances.ContainsKey(key) Then
                Return Me.InterfaceInstances[key]
            End If
            Me.CheckLimit(name, span)
            Dim bindings = Me.Bind(template.Name, template.TypeParameters, types, span)
            Me.InterfaceInstances.Add(key, name)
            Me.AddConstraintChecks(template.TypeConstraints, bindings, span)
            Me.GeneratedInterfaces.Add(Me.CloneInterface(template, name, bindings))
            Return name
        End Function

        Private Function InstantiateRoutine(template As CompilerSyntax.Routine, types As String[], span As CompilerSyntax.SourceLocation) As String
            Dim name = ClosedName(template.Name, types)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.RoutineInstances.ContainsKey(key) Then
                Return Me.RoutineInstances[key]
            End If
            Me.CheckLimit(name, span)
            Dim bindings = Me.Bind(template.Name, template.TypeParameters, types, span)
            Me.RoutineInstances.Add(key, name)
            Me.AddConstraintChecks(template.TypeConstraints, bindings, span)
            Dim routine = Me.CloneRoutine(template, bindings)
            routine.Name = name
            Me.GeneratedRoutines.Add(routine)
            Return name
        End Function

        Private Sub RegisterMethod(ownerName As String, ownerClass As CompilerSyntax.ClassDeclaration, ownerInterface As CompilerSyntax.InterfaceDeclaration, routine As CompilerSyntax.Routine, bindings As Dictionary(Of String,String))
            Dim key = CompilerSyntax.NameKey(ownerName) & "|" & CompilerSyntax.NameKey(routine.Name)
            If CompilerSyntax.NameKey(routine.Name) = "NEW" Then
                CompilerSyntax.Fail(routine.Span, "A constructor cannot independently declare generic type parameters.")
            End If
            If Me.MethodTemplates.ContainsKey(key) Then
                CompilerSyntax.Fail(routine.Span, "Duplicate generic method '" & routine.Name & "'.")
            End If
            If ownerInterface <> Nothing And (routine.Access <> 0 Or routine.VirtualKind <> 0 Or routine.Body.Count <> 0) Then
                CompilerSyntax.Fail(routine.Span, "A generic interface method must be a public signature without a body.")
            End If
            Dim template = New MethodTemplate(ownerName, routine, bindings)
            template.OwnerClass = ownerClass
            template.OwnerInterface = ownerInterface
            Me.MethodTemplates.Add(key, template)
            Me.Methods.Add(template)
        End Sub

        Private Function CloneField(field As CompilerSyntax.FieldDeclaration, bindings As Dictionary(Of String,String)) As CompilerSyntax.FieldDeclaration
            Dim result = New CompilerSyntax.FieldDeclaration(field.Name, Me.TypeName(field.TypeName, field.Span, bindings, False), field.Access, field.Span)
            result.VirtualKind = field.VirtualKind
            Return result
        End Function

        Private Function CloneMember(member As CompilerSyntax.ClassMember, bindings As Dictionary(Of String,String)) As CompilerSyntax.ClassMember
            Dim result = New CompilerSyntax.ClassMember()
            If member.Field <> Nothing Then
                result.Field = Me.CloneField(member.Field, bindings)
            Else
                If member.PropertyMember <> Nothing Then
                    Dim propertyValue = member.PropertyMember
                    Dim copy = New CompilerSyntax.PropertyDeclaration(propertyValue.Name, Me.TypeName(propertyValue.TypeName, propertyValue.Span, bindings, False), propertyValue.Access, propertyValue.Span)
                    copy.VirtualKind = propertyValue.VirtualKind
                    copy.IsReadOnly = propertyValue.IsReadOnly
                    copy.Getter = Me.CloneStatements(propertyValue.Getter, bindings)
                    copy.Setter = Me.CloneStatements(propertyValue.Setter, bindings)
                    result.PropertyMember = copy
                Else
                    result.Method = Me.CloneRoutine(member.Method, bindings)
                End If
            End If
            Return result
        End Function

        Private Function CloneRoutine(routine As CompilerSyntax.Routine, bindings As Dictionary(Of String,String)) As CompilerSyntax.Routine
            Dim result = New CompilerSyntax.Routine(routine.Name, routine.Span)
            result.Access = routine.Access
            result.VirtualKind = routine.VirtualKind
            For Each parameter In routine.Parameters
                result.Parameters.Add(New CompilerSyntax.Parameter(parameter.Name, Me.TypeName(parameter.TypeName, parameter.Span, bindings, False), parameter.Span))
            Next parameter
            result.ReturnType = Me.TypeName(routine.ReturnType, routine.Span, bindings, False)
            result.Body = Me.CloneStatements(routine.Body, bindings)
            Return result
        End Function

        Private Function CloneClass(template As CompilerSyntax.ClassDeclaration, name As String, bindings As Dictionary(Of String,String)) As CompilerSyntax.ClassDeclaration
            Dim result = New CompilerSyntax.ClassDeclaration(name, template.Span)
            result.IsAbstract = template.IsAbstract
            Dim names = New List(Of String)()
            For Each member In template.Members
                Dim memberKey = CompilerSyntax.NameKey(ClassMemberName(member))
                If names.Contains(memberKey) Then
                    CompilerSyntax.Fail(template.Span, "Duplicate class member '" & ClassMemberName(member) & "'.")
                End If
                names.Add(memberKey)
                If member.Method <> Nothing And member.Method.TypeParameters <> Nothing Then
                    Me.RegisterMethod(name, result, Nothing, member.Method, bindings)
                End If
            Next member
            result.BaseTypeName = Me.TypeName(template.BaseTypeName, template.Span, bindings, False)
            For Each baseInterface In template.Interfaces
                result.Interfaces.Add(Me.TypeName(baseInterface, template.Span, bindings, False))
            Next baseInterface
            For Each member In template.Members
                If member.Method = Nothing Or member.Method.TypeParameters = Nothing Then
                    result.Members.Add(Me.CloneMember(member, bindings))
                End If
            Next member
            Return result
        End Function

        Private Function CloneInterface(template As CompilerSyntax.InterfaceDeclaration, name As String, bindings As Dictionary(Of String,String)) As CompilerSyntax.InterfaceDeclaration
            Dim result = New CompilerSyntax.InterfaceDeclaration(name, template.Span)
            Dim names = New List(Of String)()
            For Each member In template.Members
                Dim memberKey = CompilerSyntax.NameKey(ClassMemberName(member))
                If names.Contains(memberKey) Then
                    CompilerSyntax.Fail(template.Span, "Duplicate interface member '" & ClassMemberName(member) & "'.")
                End If
                names.Add(memberKey)
                If member.Method <> Nothing And member.Method.TypeParameters <> Nothing Then
                    Me.RegisterMethod(name, Nothing, result, member.Method, bindings)
                End If
            Next member
            For Each baseInterface In template.BaseInterfaces
                result.BaseInterfaces.Add(Me.TypeName(baseInterface, template.Span, bindings, False))
            Next baseInterface
            For Each member In template.Members
                If member.Method = Nothing Or member.Method.TypeParameters = Nothing Then
                    result.Members.Add(Me.CloneMember(member, bindings))
                End If
            Next member
            Return result
        End Function
        Private Function CloneStatements(nodes As List(Of CompilerSyntax.Statement), bindings As Dictionary(Of String,String)) As List(Of CompilerSyntax.Statement)
            If nodes = Nothing Then
                Return Nothing
            End If
            Dim result = New List(Of CompilerSyntax.Statement)()
            For Each node In nodes
                Dim item = New CompilerSyntax.Statement(node.Kind, node.Span)
                item.Name = node.Name
                If node.Kind = "AssignStmt" Then
                    item.Target = Me.CloneExpression(node.Target, bindings)
                    item.Value = Me.CloneExpression(node.Value, bindings)
                Else
                    If node.Kind = "AsyncStmt" Then
                        item.Value = Me.CloneExpression(node.Value, bindings)
                        item.DeclaredType = Me.TypeName(node.DeclaredType, node.Span, bindings, False)
                    Else
                        item.DeclaredType = Me.TypeName(node.DeclaredType, node.Span, bindings, False)
                        item.Value = Me.CloneExpression(node.Value, bindings)
                    End If
                    item.Target = Me.CloneExpression(node.Target, bindings)
                End If
                item.Limit = Me.CloneExpression(node.Limit, bindings)
                item.StepValue = Me.CloneExpression(node.StepValue, bindings)
                item.Body = Me.CloneStatements(node.Body, bindings)
                item.ElseBody = Me.CloneStatements(node.ElseBody, bindings)
                item.CatchName = node.CatchName
                item.CatchSpan = node.CatchSpan
                item.CatchBody = Me.CloneStatements(node.CatchBody, bindings)
                item.FinallySpan = node.FinallySpan
                item.FinallyBody = Me.CloneStatements(node.FinallyBody, bindings)
                item.IsWait = node.IsWait
                result.Add(item)
            Next node
            Return result
        End Function

        Private Function CloneExpression(node As CompilerSyntax.Expression, bindings As Dictionary(Of String,String)) As CompilerSyntax.Expression
            If node = Nothing Then
                Return Nothing
            End If
            Dim result = New CompilerSyntax.Expression(node.Kind, node.Span)
            result.Text = node.Text
            result.IntegerValue = node.IntegerValue
            result.DoubleValue = node.DoubleValue
            result.BooleanValue = node.BooleanValue
            result.IsTryCast = node.IsTryCast
            If node.Kind = "LiteralExpr" Then
                result.ValueType = node.ValueType
            End If
            If node.Kind = "NewExpr" Or node.Kind = "NewArrayExpr" Then
                If node.Kind <> "NewExpr" Or Not Me.HasClass(node.Text) Or bindings.ContainsKey(CompilerSyntax.NameKey(node.Text)) Then
                    result.Text = Me.TypeName(node.Text, node.Span, bindings, False)
                End If
            End If
            result.Left = Me.CloneExpression(node.Left, bindings)
            result.Right = Me.CloneExpression(node.Right, bindings)
            If node.Kind = "CastExpr" Then
                result.Text = Me.TypeName(node.Text, node.Span, bindings, False)
            End If
            If node.TypeArguments <> Nothing Then
                result.TypeArguments = New List(Of String)()
                For Each argument In node.TypeArguments
                    result.TypeArguments.Add(Me.TypeName(argument, node.Span, bindings, True))
                Next argument
                If node.Kind = "CallExpr" And result.Left <> Nothing And result.Left.Kind = "NameExpr" Then
                    Dim key = CompilerSyntax.NameKey(result.Left.Text)
                    If Me.RoutineTemplates.ContainsKey(key) Then
                        result.Text = Me.InstantiateRoutine(Me.RoutineTemplates[key], result.TypeArguments.ToArray(), node.Span)
                        result.Left.Text = result.Text
                        result.TypeArguments = Nothing
                    End If
                End If
            End If
            If node.Arguments <> Nothing Then
                result.Arguments = New List(Of CompilerSyntax.Expression)()
                For Each argument In node.Arguments
                    result.Arguments.Add(Me.CloneExpression(argument, bindings))
                Next argument
            End If
            Return result
        End Function

        Public Sub Prepare()
            Me.ValidateOpenContracts()
            Dim emptyBindings = New Dictionary(Of String,String)()
            For Each item In Me.Tree.Classes
                If item.TypeParameters = Nothing Then
                    Me.OrdinaryClasses.Add(Me.CloneClass(item, item.Name, emptyBindings))
                End If
            Next item
            For Each routine In Me.Tree.Routines
                If routine.TypeParameters = Nothing Then
                    Me.OrdinaryRoutines.Add(Me.CloneRoutine(routine, emptyBindings))
                End If
            Next routine
            Dim records = New List(Of CompilerSyntax.RecordDeclaration)()
            For Each record In Me.Tree.Records
                Dim closed = New CompilerSyntax.RecordDeclaration(record.Name, record.Span)
                For Each field In record.Fields
                    closed.Fields.Add(Me.CloneField(field, emptyBindings))
                Next field
                records.Add(closed)
            Next record
            Me.Tree.Records = records
            For Each item In Me.Tree.Interfaces
                If item.TypeParameters = Nothing Then
                    Me.OrdinaryInterfaces.Add(Me.CloneInterface(item, item.Name, emptyBindings))
                End If
            Next item
            Me.Tree.Statements = Me.CloneStatements(Me.Tree.Statements, emptyBindings)
            Me.Refresh()
        End Sub

        Private Function SymbolicName(name As String, parameters As List(Of String)) As String
            Dim types = New List(Of String)()
            For index As Integer = 0 To parameters.Count - 1
                types.Add("$open" & ToStr(index) & "_" & parameters[index])
            Next index
            Return ClosedName(name, types.ToArray())
        End Function

        Private Function Substitute(name As String, bindings As Dictionary(Of String,String)) As String
            Dim key = CompilerSyntax.NameKey(name)
            If bindings.ContainsKey(key) Then
                Return bindings[key]
            End If
            If Right(name, 2) = "[]" Then
                Return Me.Substitute(Left(name, Len(name) - 2), bindings) & "[]"
            End If
            If Right(name, 1) = "?" Then
                Return Me.Substitute(Left(name, Len(name) - 1), bindings) & "?"
            End If
            If Definition(name) <> name Then
                Dim types = Arguments(name)
                For index As Integer = 0 To Len(types) - 1
                    types[index] = Me.Substitute(types[index], bindings)
                Next index
                Return ClosedName(Definition(name), types)
            End If
            Return name
        End Function

        Private Function OpenBindings(name As String, parameters As List(Of String), span As CompilerSyntax.SourceLocation) As Dictionary(Of String,String)
            If parameters = Nothing Then
                parameters = New List(Of String)()
            End If
            Return Me.Bind(name, parameters, Arguments(name), span)
        End Function

        Private Function OpenClass(source As CompilerSyntax.ClassDeclaration, name As String) As CompilerSyntax.ClassDeclaration
            Dim bindings = Me.OpenBindings(name, source.TypeParameters, source.Span)
            Dim result = New CompilerSyntax.ClassDeclaration(name, source.Span)
            result.IsAbstract = source.IsAbstract
            result.BaseTypeName = Me.Substitute(source.BaseTypeName, bindings)
            For Each contract In source.Interfaces
                result.Interfaces.Add(Me.Substitute(contract, bindings))
            Next contract
            Dim names = New List(Of String)()
            For Each member In source.Members
                Dim key = CompilerSyntax.NameKey(ClassMemberName(member))
                If names.Contains(key) Then
                    CompilerSyntax.Fail(source.Span, "Duplicate class member '" & ClassMemberName(member) & "'.")
                End If
                names.Add(key)
                If member.Method <> Nothing And member.Method.TypeParameters <> Nothing Then
                    Me.RegisterMethod(name, result, Nothing, member.Method, bindings)
                Else
                    result.Members.Add(member)
                End If
            Next member
            Return result
        End Function

        Private Function OpenInterface(source As CompilerSyntax.InterfaceDeclaration, name As String) As CompilerSyntax.InterfaceDeclaration
            Dim bindings = Me.OpenBindings(name, source.TypeParameters, source.Span)
            Dim result = New CompilerSyntax.InterfaceDeclaration(name, source.Span)
            For Each parent In source.BaseInterfaces
                result.BaseInterfaces.Add(Me.Substitute(parent, bindings))
            Next parent
            Dim names = New List(Of String)()
            For Each member In source.Members
                Dim key = CompilerSyntax.NameKey(ClassMemberName(member))
                If names.Contains(key) Then
                    CompilerSyntax.Fail(source.Span, "Duplicate interface member '" & ClassMemberName(member) & "'.")
                End If
                names.Add(key)
                If member.Method <> Nothing And member.Method.TypeParameters <> Nothing Then
                    Me.RegisterMethod(name, Nothing, result, member.Method, bindings)
                Else
                    result.Members.Add(member)
                End If
            Next member
            Return result
        End Function

        Private Sub ValidateOpenContracts()
            If Me.ClassTemplates.Count = 0 And Me.InterfaceTemplates.Count = 0 Then
                Return
            End If
            Dim classMap = New Dictionary(Of String,CompilerSyntax.ClassDeclaration)()
            Dim interfaceMap = New Dictionary(Of String,CompilerSyntax.InterfaceDeclaration)()
            Dim classes = New List(Of CompilerSyntax.ClassDeclaration)()
            Dim interfaces = New List(Of CompilerSyntax.InterfaceDeclaration)()
            Dim classNames = New List(Of String)()
            Dim interfaceNames = New List(Of String)()
            Dim visited = New List(Of String)()
            classMap.Add("API", CompilerApi.Declaration())
            For Each item In Me.Tree.Classes
                classMap.Add(CompilerSyntax.NameKey(item.Name), item)
                If item.TypeParameters <> Nothing Then
                    classNames.Add(Me.SymbolicName(item.Name, item.TypeParameters))
                End If
            Next item
            For Each item In Me.Tree.Interfaces
                interfaceMap.Add(CompilerSyntax.NameKey(item.Name), item)
                If item.TypeParameters <> Nothing Then
                    interfaceNames.Add(Me.SymbolicName(item.Name, item.TypeParameters))
                End If
            Next item
            Dim classIndex = 0
            Dim interfaceIndex = 0
            While classIndex < classNames.Count
                Dim name = classNames[classIndex]
                Dim key = CompilerSyntax.NameKey(name)
                If Not visited.Contains(key) Then
                    If Len(name) > 8192 Or classes.Count + interfaces.Count > 512 + Me.Tree.Classes.Count + Me.Tree.Interfaces.Count Then
                        CompilerSyntax.Fail(Me.Tree.Span, "Generic inheritance specialization limit exceeded.")
                    End If
                    visited.Add(key)
                    Dim definitionKey = CompilerSyntax.NameKey(Definition(name))
                    If Not classMap.ContainsKey(definitionKey) Then
                        CompilerSyntax.Fail(Me.Tree.Span, "Unknown base class '" & name & "'.")
                    End If
                    Dim item = Me.OpenClass(classMap[definitionKey], name)
                    classes.Add(item)
                    If item.BaseTypeName <> "" Then
                        classNames.Add(item.BaseTypeName)
                    End If
                    For Each contract In item.Interfaces
                        interfaceNames.Add(contract)
                    Next contract
                End If
                classIndex = classIndex + 1
            End While
            While interfaceIndex < interfaceNames.Count
                Dim name = interfaceNames[interfaceIndex]
                Dim key = CompilerSyntax.NameKey(name)
                If Not visited.Contains(key) Then
                    If Len(name) > 8192 Or classes.Count + interfaces.Count > 512 + Me.Tree.Classes.Count + Me.Tree.Interfaces.Count Then
                        CompilerSyntax.Fail(Me.Tree.Span, "Generic inheritance specialization limit exceeded.")
                    End If
                    visited.Add(key)
                    Dim definitionKey = CompilerSyntax.NameKey(Definition(name))
                    If Not interfaceMap.ContainsKey(definitionKey) Then
                        CompilerSyntax.Fail(Me.Tree.Span, "Unknown base interface '" & name & "'.")
                    End If
                    Dim item = Me.OpenInterface(interfaceMap[definitionKey], name)
                    interfaces.Add(item)
                    For Each parent In item.BaseInterfaces
                        interfaceNames.Add(parent)
                    Next parent
                End If
                interfaceIndex = interfaceIndex + 1
            End While
            Me.ValidateMethodContracts(classes, interfaces)
            Me.Methods = New List(Of MethodTemplate)()
            Me.MethodTemplates = New Dictionary(Of String,MethodTemplate)()
        End Sub

        Public Sub Refresh()
            Dim complete = False
            While Not complete
                Me.Publish()
                Me.ValidateMethodContracts(Me.Tree.Classes, Me.Tree.Interfaces)
                complete = True
                For Each request In Me.MethodRequests
                    If Me.PropagateMethod(request) Then
                        complete = False
                    End If
                Next request
            End While
            Me.Pending = False
        End Sub

        Private Sub Publish()
            Me.Tree.Classes = New List(Of CompilerSyntax.ClassDeclaration)()
            For Each item In Me.OrdinaryClasses
                Me.Tree.Classes.Add(item)
            Next item
            For Each item In Me.GeneratedClasses
                Me.Tree.Classes.Add(item)
            Next item
            Me.Tree.Routines = New List(Of CompilerSyntax.Routine)()
            For Each item In Me.OrdinaryRoutines
                Me.Tree.Routines.Add(item)
            Next item
            For Each item In Me.GeneratedRoutines
                Me.Tree.Routines.Add(item)
            Next item
            Me.Tree.Interfaces = New List(Of CompilerSyntax.InterfaceDeclaration)()
            For Each item In Me.OrdinaryInterfaces
                Me.Tree.Interfaces.Add(item)
            Next item
            For Each item In Me.GeneratedInterfaces
                Me.Tree.Interfaces.Add(item)
            Next item
        End Sub

        Private Sub Match(formal As String, actual As String, parameters As List(Of String), inferred As Dictionary(Of String,String), outerBindings As Dictionary(Of String,String), name As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(formal)
            If actual = "Nothing" Or outerBindings.ContainsKey(key) Then
                Return
            End If
            For Each parameter In parameters
                If CompilerSyntax.NameKey(parameter) = key Then
                    If inferred.ContainsKey(key) And CompilerSyntax.NameKey(inferred[key]) <> CompilerSyntax.NameKey(actual) Then
                        CompilerSyntax.Fail(span, "Conflicting inferred types for '" & formal & "' of '" & name & "'.")
                    End If
                    inferred[key] = actual
                    Return
                End If
            Next parameter
            If Right(formal, 2) = "[]" And Right(actual, 2) = "[]" Then
                Me.Match(Left(formal, Len(formal) - 2), Left(actual, Len(actual) - 2), parameters, inferred, outerBindings, name, span)
                Return
            End If
            If Right(formal, 1) = "?" Then
                If Right(actual, 1) = "?" Then
                    actual = Left(actual, Len(actual) - 1)
                End If
                Me.Match(Left(formal, Len(formal) - 1), actual, parameters, inferred, outerBindings, name, span)
                Return
            End If
            If CompilerSyntax.NameKey(Definition(formal)) = CompilerSyntax.NameKey(Definition(actual)) Then
                Dim formalTypes = Arguments(formal)
                Dim actualTypes = Arguments(actual)
                If Len(formalTypes) = Len(actualTypes) Then
                    For index As Integer = 0 To Len(formalTypes) - 1
                        Me.Match(formalTypes[index], actualTypes[index], parameters, inferred, outerBindings, name, span)
                    Next index
                End If
            End If
        End Sub

        Private Function Infer(name As String, parameters As List(Of String), formals As List(Of CompilerSyntax.Parameter), actualTypes As String[], outerBindings As Dictionary(Of String,String), span As CompilerSyntax.SourceLocation) As String[]
            If formals.Count <> Len(actualTypes) Then
                CompilerSyntax.Fail(span, "'" & name & "' expects " & ToStr(formals.Count) & " arguments, but received " & ToStr(Len(actualTypes)) & ".")
            End If
            Dim inferred = New Dictionary(Of String,String)()
            For index As Integer = 0 To formals.Count - 1
                Me.Match(formals[index].TypeName, actualTypes[index], parameters, inferred, outerBindings, name, span)
            Next index
            Dim types = New List(Of String)()
            For Each parameter In parameters
                Dim key = CompilerSyntax.NameKey(parameter)
                If Not inferred.ContainsKey(key) Then
                    CompilerSyntax.Fail(span, "Cannot infer type argument '" & parameter & "' of '" & name & "'. Specify explicit type arguments.")
                End If
                types.Add(inferred[key])
            Next parameter
            Return types.ToArray()
        End Function

        Private Function CallTypes(routine As CompilerSyntax.Routine, call As CompilerSyntax.Expression, actualTypes As String[], bindings As Dictionary(Of String,String)) As String[]
            If call.TypeArguments <> Nothing Then
                Return call.TypeArguments.ToArray()
            End If
            Return Me.Infer(routine.Name, routine.TypeParameters, routine.Parameters, actualTypes, bindings, call.Span)
        End Function

        Public Sub SpecializeRoutineCall(call As CompilerSyntax.Expression, name As String, actualTypes As String[], receiverSyntax As Boolean)
            Dim template = Me.RoutineTemplates[CompilerSyntax.NameKey(name)]
            Dim types = Me.CallTypes(template, call, actualTypes, New Dictionary(Of String,String)())
            Dim specializedName = ClosedName(template.Name, types)
            Dim pending = Not Me.RoutineInstances.ContainsKey(CompilerSyntax.NameKey(specializedName))
            specializedName = Me.InstantiateRoutine(template, types, call.Span)
            If receiverSyntax Then
                specializedName = Mid(specializedName, Len(name) - Len(call.Left.Text) + 1, Len(specializedName) - Len(name) + Len(call.Left.Text))
            End If
            call.Left.Text = specializedName
            call.Text = specializedName
            call.TypeArguments = Nothing
            If pending Then
                Me.Pending = True
                Throw "Compiler generic expansion pending."
            End If
        End Sub

        Public Sub SpecializeCreation(node As CompilerSyntax.Expression, actualTypes As String[])
            Dim template = Me.ClassTemplates[CompilerSyntax.NameKey(node.Text)]
            Dim formals = New List(Of CompilerSyntax.Parameter)()
            For Each member In template.Members
                If member.Method <> Nothing And CompilerSyntax.NameKey(member.Method.Name) = "NEW" Then
                    formals = member.Method.Parameters
                End If
            Next member
            Dim types = Me.Infer(template.Name, template.TypeParameters, formals, actualTypes, New Dictionary(Of String,String)(), node.Span)
            Dim specializedName = ClosedName(template.Name, types)
            Dim pending = Not Me.ClassInstances.ContainsKey(CompilerSyntax.NameKey(specializedName))
            node.Text = Me.InstantiateClass(template, types, node.Span)
            If pending Then
                Me.Pending = True
                Throw "Compiler generic expansion pending."
            End If
        End Sub

        Private Function NormalizeType(name As String, template As MethodTemplate) As String
            Dim key = CompilerSyntax.NameKey(name)
            If template.Bindings.ContainsKey(key) Then
                Return CompilerSyntax.NameKey(template.Bindings[key])
            End If
            For index As Integer = 0 To template.Routine.TypeParameters.Count - 1
                If key = CompilerSyntax.NameKey(template.Routine.TypeParameters[index]) Then
                    Return "$" & ToStr(index)
                End If
            Next index
            If Right(name, 2) = "[]" Then
                Return Me.NormalizeType(Left(name, Len(name) - 2), template) & "[]"
            End If
            If Right(name, 1) = "?" Then
                Return Me.NormalizeType(Left(name, Len(name) - 1), template) & "?"
            End If
            If Definition(name) <> name Then
                Dim arguments = Arguments(name)
                For index As Integer = 0 To Len(arguments) - 1
                    arguments[index] = Me.NormalizeType(arguments[index], template)
                Next index
                Return CompilerSyntax.NameKey(ClosedName(Definition(name), arguments))
            End If
            Return key
        End Function

        Private Function Requirements(template As MethodTemplate, parameter As String) As List(Of String)
            Dim result = New List(Of String)()
            If template.Routine.TypeConstraints <> Nothing Then
                For Each constraint In template.Routine.TypeConstraints
                    If CompilerSyntax.NameKey(constraint.Key) = CompilerSyntax.NameKey(parameter) Then
                        For Each requirement In constraint.Value
                            result.Add(Me.NormalizeType(requirement, template))
                        Next requirement
                    End If
                Next constraint
            End If
            Return result
        End Function

        Private Function MatchTemplates(expected As MethodTemplate, actual As MethodTemplate) As Boolean
            Dim first = expected.Routine
            Dim second = actual.Routine
            If first.TypeParameters.Count <> second.TypeParameters.Count Or first.Parameters.Count <> second.Parameters.Count Then
                Return False
            End If
            If Me.NormalizeType(first.ReturnType, expected) <> Me.NormalizeType(second.ReturnType, actual) Then
                Return False
            End If
            For index As Integer = 0 To first.Parameters.Count - 1
                If Me.NormalizeType(first.Parameters[index].TypeName, expected) <> Me.NormalizeType(second.Parameters[index].TypeName, actual) Then
                    Return False
                End If
            Next index
            For index As Integer = 0 To first.TypeParameters.Count - 1
                Dim leftRequirements = Me.Requirements(expected, first.TypeParameters[index])
                Dim rightRequirements = Me.Requirements(actual, second.TypeParameters[index])
                If leftRequirements.Count <> rightRequirements.Count Then
                    Return False
                End If
                For Each requirement In leftRequirements
                    If Not rightRequirements.Contains(requirement) Then
                        Return False
                    End If
                Next requirement
            Next index
            Return True
        End Function

        Private Function OwnMembers(owner As String, members As List(Of CompilerSyntax.ClassMember)) As List(Of OpenMember)
            Dim result = New List(Of OpenMember)()
            For Each member In members
                result.Add(New OpenMember(owner, member, Nothing))
            Next member
            For Each template In Me.Methods
                If CompilerSyntax.NameKey(template.OwnerName) = CompilerSyntax.NameKey(owner) Then
                    Dim member = New CompilerSyntax.ClassMember()
                    member.Method = template.Routine
                    result.Add(New OpenMember(owner, member, template))
                End If
            Next template
            Return result
        End Function

        Private Sub CheckShared(leftMember As OpenMember, rightMember As OpenMember, span As CompilerSyntax.SourceLocation, description As String)
            If leftMember.Template = Nothing And rightMember.Template = Nothing Then
                Return
            End If
            If leftMember.Template = Nothing Or rightMember.Template = Nothing Or Not Me.MatchTemplates(leftMember.Template, rightMember.Template) Then
                CompilerSyntax.Fail(span, description & " '" & leftMember.Name() & "' must match generic signature and constraints.")
            End If
            If Not leftMember.Template.Links.Contains(rightMember.Template) Then
                leftMember.Template.Links.Add(rightMember.Template)
                rightMember.Template.Links.Add(leftMember.Template)
            End If
        End Sub

        Private Function InterfaceChain(roots As List(Of String), interfaces As Dictionary(Of String,CompilerSyntax.InterfaceDeclaration)) As List(Of CompilerSyntax.InterfaceDeclaration)
            Dim remaining = New List(Of String)()
            For index As Integer = roots.Count - 1 To 0 Step -1
                remaining.Add(roots[index])
            Next index
            Dim visited = New List(Of String)()
            Dim result = New List(Of CompilerSyntax.InterfaceDeclaration)()
            While remaining.Count > 0
                Dim name = remaining[remaining.Count - 1]
                remaining.RemoveAt(remaining.Count - 1)
                Dim key = CompilerSyntax.NameKey(name)
                If Not visited.Contains(key) And interfaces.ContainsKey(key) Then
                    visited.Add(key)
                    Dim declaration = interfaces[key]
                    result.Add(declaration)
                    For index As Integer = declaration.BaseInterfaces.Count - 1 To 0 Step -1
                        remaining.Add(declaration.BaseInterfaces[index])
                    Next index
                End If
            End While
            Return result
        End Function

        Private Sub ValidateMethodContracts(classes As List(Of CompilerSyntax.ClassDeclaration), contracts As List(Of CompilerSyntax.InterfaceDeclaration))
            Dim classMap = New Dictionary(Of String,CompilerSyntax.ClassDeclaration)()
            Dim interfaceMap = New Dictionary(Of String,CompilerSyntax.InterfaceDeclaration)()
            For Each item In classes
                classMap.Add(CompilerSyntax.NameKey(item.Name), item)
            Next item
            For Each item In contracts
                interfaceMap.Add(CompilerSyntax.NameKey(item.Name), item)
            Next item
            For Each template In Me.Methods
                template.Links = New List(Of MethodTemplate)()
            Next template
            For Each declaration In contracts
                Dim roots = New List(Of String)()
                roots.Add(declaration.Name)
                Me.InterfaceRequirements(roots, interfaceMap, declaration.Span)
            Next declaration
            For Each declaration In classes
                Me.ValidateClassMethods(declaration, classMap, interfaceMap)
            Next declaration
        End Sub

        Private Function InterfaceRequirements(roots As List(Of String), interfaces As Dictionary(Of String,CompilerSyntax.InterfaceDeclaration), span As CompilerSyntax.SourceLocation) As Dictionary(Of String,OpenMember)
            Dim required = New Dictionary(Of String,OpenMember)()
            For Each contract In Me.InterfaceChain(roots, interfaces)
                For Each member In Me.OwnMembers(contract.Name, contract.Members)
                    Dim key = CompilerSyntax.NameKey(member.Name())
                    If required.ContainsKey(key) Then
                        Me.CheckShared(required[key], member, span, "Conflicting interface member")
                    Else
                        required.Add(key, member)
                    End If
                Next member
            Next contract
            Return required
        End Function

        Private Sub ValidateClassMethods(declaration As CompilerSyntax.ClassDeclaration, classes As Dictionary(Of String,CompilerSyntax.ClassDeclaration), interfaces As Dictionary(Of String,CompilerSyntax.InterfaceDeclaration))
            Dim chain = New List(Of CompilerSyntax.ClassDeclaration)()
            Dim visited = New List(Of String)()
            Dim current = declaration
            While current <> Nothing And Not visited.Contains(CompilerSyntax.NameKey(current.Name))
                visited.Add(CompilerSyntax.NameKey(current.Name))
                chain.Add(current)
                Dim baseKey = CompilerSyntax.NameKey(current.BaseTypeName)
                If classes.ContainsKey(baseKey) Then
                    current = classes[baseKey]
                Else
                    current = Nothing
                End If
            End While
            Dim inherited = New Dictionary(Of String,OpenMember)()
            For index As Integer = 1 To chain.Count - 1
                Dim parent = chain[index]
                For Each member In Me.OwnMembers(parent.Name, parent.Members)
                    Dim key = CompilerSyntax.NameKey(member.Name())
                    If key <> "NEW" And Not inherited.ContainsKey(key) Then
                        inherited.Add(key, member)
                    End If
                Next member
            Next index
            For Each member In Me.OwnMembers(declaration.Name, declaration.Members)
                Dim key = CompilerSyntax.NameKey(member.Name())
                Dim prior As OpenMember = Nothing
                If inherited.ContainsKey(key) Then
                    prior = inherited[key]
                End If
                Me.ValidateOverride(declaration, member, prior)
            Next member
            Me.ValidateEffectiveMethods(declaration, chain, interfaces)
        End Sub

        Private Sub ValidateOverride(declaration As CompilerSyntax.ClassDeclaration, member As OpenMember, prior As OpenMember)
            If member.Template = Nothing And (prior = Nothing Or prior.Template = Nothing) Then
                Return
            End If
            If member.Template <> Nothing And member.VirtualKind() <> 0 And member.Access() = 1 Then
                CompilerSyntax.Fail(member.Span(), "Private generic method cannot be abstract, overridable or override a member.")
            End If
            If member.Template <> Nothing And member.VirtualKind() = 3 And (Not declaration.IsAbstract Or member.Template.Routine.Body.Count <> 0) Then
                CompilerSyntax.Fail(member.Span(), "Abstract generic method requires an abstract class and no body.")
            End If
            If member.VirtualKind() = 2 Then
                If prior = Nothing Or prior.VirtualKind() = 0 Then
                    CompilerSyntax.Fail(member.Span(), "Cannot override '" & member.Name() & "': no overridable base member exists.")
                End If
                If prior.Access() <> member.Access() Then
                    CompilerSyntax.Fail(member.Span(), "Override of generic method must match base member access.")
                End If
                Me.CheckShared(prior, member, member.Span(), "Override of")
            Else
                If prior <> Nothing Then
                    CompilerSyntax.Fail(member.Span(), "Member '" & member.Name() & "' would hide an inherited member; only an explicit override is permitted.")
                End If
            End If
        End Sub

        Private Sub ValidateEffectiveMethods(declaration As CompilerSyntax.ClassDeclaration, chain As List(Of CompilerSyntax.ClassDeclaration), interfaces As Dictionary(Of String,CompilerSyntax.InterfaceDeclaration))
            Dim effective = New Dictionary(Of String,OpenMember)()
            Dim roots = New List(Of String)()
            For Each parent In chain
                For Each member In Me.OwnMembers(parent.Name, parent.Members)
                    Dim key = CompilerSyntax.NameKey(member.Name())
                    If Not effective.ContainsKey(key) Then
                        effective.Add(key, member)
                    End If
                Next member
                For Each contract In parent.Interfaces
                    roots.Add(contract)
                Next contract
            Next parent
            If Not declaration.IsAbstract Then
                For Each entry In effective
                    If entry.Value.Template <> Nothing And entry.Value.VirtualKind() = 3 Then
                        CompilerSyntax.Fail(declaration.Span, "Class '" & declaration.Name & "' must implement abstract member '" & entry.Value.Name() & "'.")
                    End If
                Next entry
            End If
            For Each entry In Me.InterfaceRequirements(roots, interfaces, declaration.Span)
                Dim member = entry.Value
                Dim implementation As OpenMember = Nothing
                If effective.ContainsKey(entry.Key) Then
                    implementation = effective[entry.Key]
                End If
                If member.Template <> Nothing Or (implementation <> Nothing And implementation.Template <> Nothing) Then
                    If implementation <> Nothing Or Not declaration.IsAbstract Then
                        If implementation = Nothing Or implementation.Access() <> 0 Or member.Template = Nothing Or implementation.Template = Nothing Or Not Me.MatchTemplates(member.Template, implementation.Template) Then
                            CompilerSyntax.Fail(declaration.Span, "Class '" & declaration.Name & "' does not implement generic contract '" & member.Name() & "' of interface '" & member.Owner & "' with a matching public signature and constraints.")
                        End If
                        Me.CheckShared(member, implementation, declaration.Span, "Interface implementation")
                    End If
                End If
            Next entry
        End Sub

        Private Function InstantiateMethod(template As MethodTemplate, types As String[], span As CompilerSyntax.SourceLocation) As Boolean
            Dim name = ClosedName(template.Routine.Name, types)
            Dim key = CompilerSyntax.NameKey(name)
            If template.Instances.ContainsKey(key) Then
                Return False
            End If
            Me.CheckLimit(name, span)
            Dim bindings = Me.Bind(template.Routine.Name, template.Routine.TypeParameters, types, span)
            For Each entry In template.Bindings
                If bindings.ContainsKey(entry.Key) Then
                    CompilerSyntax.Fail(span, "Generic method type parameter shadows class type parameter '" & entry.Key & "'.")
                End If
                bindings.Add(entry.Key, entry.Value)
            Next entry
            template.Instances.Add(key, True)
            Me.MethodCount = Me.MethodCount + 1
            Me.AddConstraintChecks(template.Routine.TypeConstraints, bindings, span)
            Dim member = New CompilerSyntax.ClassMember()
            member.Method = Me.CloneRoutine(template.Routine, bindings)
            member.Method.Name = name
            If template.OwnerClass <> Nothing Then
                template.OwnerClass.Members.Add(member)
            Else
                template.OwnerInterface.Members.Add(member)
            End If
            Return True
        End Function

        Public Sub SpecializeMethodCall(call As CompilerSyntax.Expression, ownerName As String, actualTypes As String[])
            Dim template = Me.MethodTemplates[CompilerSyntax.NameKey(ownerName) & "|" & CompilerSyntax.NameKey(call.Left.Text)]
            Dim types = Me.CallTypes(template.Routine, call, actualTypes, template.Bindings)
            Dim request = New MethodRequest(template, types, call.Span)
            Me.MethodRequests.Add(request)
            Dim pending = Me.PropagateMethod(request)
            call.Left.Text = ClosedName(template.Routine.Name, types)
            call.TypeArguments = Nothing
            If pending Then
                Me.Pending = True
                Throw "Compiler generic expansion pending."
            End If
        End Sub

        Private Function PropagateMethod(request As MethodRequest) As Boolean
            Dim related = New List(Of MethodTemplate)()
            related.Add(request.Template)
            Dim index = 0
            Dim pending = False
            While index < related.Count
                Dim current = related[index]
                If Me.InstantiateMethod(current, request.Types, request.Span) Then
                    pending = True
                End If
                For Each candidate In current.Links
                    If Not related.Contains(candidate) Then
                        related.Add(candidate)
                    End If
                Next candidate
                index = index + 1
            End While
            Return pending
        End Function
    End Class
End Module
