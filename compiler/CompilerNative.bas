Module CompilerNative
    Import CompilerSyntax

    ' Static contracts for runtime-provided objects. Signatures contain the return
    ' type followed by argument types; alternatives represent ordinary overloads.
    Function CanonicalType(typeName As String) As String
        If InStr(typeName, ".") > 0 Then
            Return ""
        End If
        Dim key = CompilerSyntax.NameKey(typeName)
        If key = "" Or InStr(key, "|") > 0 Then
            Return ""
        End If
        Dim types = "|UIWindow|UIElement|UIEvent|UICanvas|MapView|MapLayer|InferenceConversation|InferenceStream|MCPServer|MCPTool|MCPPrompt|MCPResource|BinaryData|HttpResponse|ProgramResult|RegexMatchResult|Database|DBValue|DBExpr|DBWindow|DBQuery|DBColumn|DBTable|DBMigration|"
        Dim match = InStr(UCase(types), "|" & key & "|")
        If match > 0 Then
            Return Mid(types, match + 1, Len(key))
        End If
        Return ""
    End Function

    Function IsType(typeName As String) As Boolean
        Return CanonicalType(typeName) <> ""
    End Function

    Function PropertyType(typeName As String, name As String) As String
        If InStr(typeName, ".") > 0 Then
            Return ""
        End If
        Dim typeKey = CompilerSyntax.NameKey(typeName)
        If typeKey = "REGEXMATCHRESULT" Then
            Dim contracts = New List(Of String)()
            contracts.Add("VALUE=String")
            contracts.Add("INDEX/LENGTH/GROUPCOUNT=Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "UIWINDOW" Then
            Dim contracts = New List(Of String)()
            contracts.Add("TITLE/BACKEND=String")
            contracts.Add("WIDTH/HEIGHT=Integer")
            contracts.Add("ISOPEN/RESPONSIVE/TRACKRESIZE=Boolean")
            contracts.Add("ROOT=UIElement")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "UIELEMENT" Then
            Dim contracts = New List(Of String)()
            contracts.Add("KIND/NAME/SELECTEDTEXT/FORMMODE/TEXT/ORIENTATION=String")
            contracts.Add("CHILDREN=UIElement[]")
            contracts.Add("EDITABLE/FORMDIRTY/CHECKED/ENABLED/VISIBLE/TRACKINPUT/RESPONSIVE/WRAP=Boolean")
            contracts.Add("EDITABLECOLUMNS/ITEMS/COLUMNS=String[]")
            contracts.Add("WIDTH/HEIGHT/ROW/COLUMN/ROWSPAN/COLUMNSPAN/SPACING/SELECTEDINDEX=Integer")
            contracts.Add("DATA=CsvTable")
            contracts.Add("CANVAS=UICanvas")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "UIEVENT" Then
            Dim contracts = New List(Of String)()
            contracts.Add("KIND/NAME/TEXT/COLUMNNAME/OLDTEXT/BUTTON/KEY=String")
            contracts.Add("TARGET=UIElement")
            contracts.Add("CHECKED/SHIFT/CONTROL/ALT=Boolean")
            contracts.Add("SELECTEDINDEX/ROWINDEX/COLUMNINDEX=Integer")
            contracts.Add("X/Y/CANVASREVISION/CLIENTWIDTH/CLIENTHEIGHT=Integer?")
            contracts.Add("DELTAX/DELTAY=Double")
            contracts.Add("OLDVALUE=DBValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "UICANVAS" Then
            Dim contracts = New List(Of String)()
            contracts.Add("WIDTH/HEIGHT/REVISION=Integer")
            contracts.Add("ISWEBPAGE=Boolean")
            contracts.Add("WEBURL=String?")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MAPVIEW" Then
            Dim contracts = New List(Of String)()
            contracts.Add("CANVAS=UICanvas")
            contracts.Add("LONGITUDE/LATITUDE/ZOOM=Double")
            contracts.Add("PROJECTION/BACKGROUND/BASEMAP/ATTRIBUTION=String")
            contracts.Add("LAYERCOUNT=Integer")
            contracts.Add("LAYERS=MapLayer[]")
            contracts.Add("SELECTION=JsonValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MAPLAYER" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME/FILL/STROKE=String")
            contracts.Add("VISIBLE=Boolean")
            contracts.Add("OPACITY/STROKEWIDTH/POINTRADIUS=Double")
            contracts.Add("FEATURECOUNT=Integer")
            contracts.Add("GEOJSON=JsonValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "INFERENCECONVERSATION" Then
            Dim contracts = New List(Of String)()
            contracts.Add("PROVIDER/MODEL=String")
            contracts.Add("HISTORY=JsonValue")
            contracts.Add("TURNCOUNT=Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "INFERENCESTREAM" Then
            Dim contracts = New List(Of String)()
            contracts.Add("ISCOMPLETE/ISCLOSED=Boolean")
            contracts.Add("RESULT=JsonValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MCPSERVER" Then
            Dim contracts = New List(Of String)()
            contracts.Add("URL/SERVERNAME=String")
            contracts.Add("ISCLOSED=Boolean")
            contracts.Add("TOOLS=MCPTool[]")
            contracts.Add("PROMPTS/SKILLS=MCPPrompt[]")
            contracts.Add("RESOURCES=MCPResource[]")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MCPTOOL" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME/DESCRIPTION=String")
            contracts.Add("INPUTSCHEMA=JsonValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MCPPROMPT" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME/DESCRIPTION=String")
            contracts.Add("ARGUMENTS=JsonValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MCPRESOURCE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME/DESCRIPTION/URI/MIMETYPE=String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "PROGRAMRESULT" Then
            Dim contracts = New List(Of String)()
            contracts.Add("OUTPUT/ERROROUTPUT=String")
            contracts.Add("EXITCODE=Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "BINARYDATA" Then
            Dim contracts = New List(Of String)()
            contracts.Add("MIMETYPE/BASE64=String")
            contracts.Add("LENGTH=Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "HTTPRESPONSE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("STATUSCODE=Integer")
            contracts.Add("URL/REASONPHRASE/BODY=String")
            contracts.Add("DATA=BinaryData")
            contracts.Add("ISSUCCESS=Boolean")
            contracts.Add("HEADERS=Dictionary(Of String,String[])")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DATABASE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("DRIVER=String")
            contracts.Add("ISOPEN/SUPPORTSTRANSACTIONS/SUPPORTSSAVEPOINTS/SUPPORTSRETURNING/SUPPORTSTRANSACTIONALDDL/SUPPORTSJOINEDQUERIES/SUPPORTSADVANCEDQUERIES/SUPPORTSANALYTICQUERIES/SUPPORTSFORMULAEVALUATION=Boolean")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBVALUE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("KIND=String")
            contracts.Add("ISNULL=Boolean")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBEXPR" Then
            Dim contracts = New List(Of String)()
            contracts.Add("KIND=String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBWINDOW" Then
            Dim contracts = New List(Of String)()
            contracts.Add("PARTITIONCOLUMNS=String[]")
            contracts.Add("HASFRAME=Boolean")
            contracts.Add("FRAMESTART/FRAMEEND=Integer?")
            contracts.Add("ORDERCOUNT=Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBQUERY" Then
            Dim contracts = New List(Of String)()
            contracts.Add("TABLE=String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBCOLUMN" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME/TYPE=String")
            contracts.Add("NULLABLE/HASDEFAULT/ISIDENTITY=Boolean")
            contracts.Add("LENGTH=Integer?")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBTABLE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME=String")
            contracts.Add("COLUMNS=DBColumn[]")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBMIGRATION" Then
            Dim contracts = New List(Of String)()
            contracts.Add("NAME=String")
            contracts.Add("VERSION/STEPCOUNT=Integer")
            Return LookupContract(name, contracts)
        End If
        Return ""
    End Function

    Function MethodSignature(typeName As String, name As String) As String
        Dim typeKey = CompilerSyntax.NameKey(typeName)
        If typeKey = "REGEXMATCHRESULT" And CompilerSyntax.NameKey(name) = "GROUP" Then
            Return "String?|Integer;String?|String"
        End If
        If typeKey = "UIWINDOW" Then
            Dim contracts = New List(Of String)()
            contracts.Add("ADD=Void|@Element")
            contracts.Add("FIND=UIElement|String")
            contracts.Add("LOADXML/LOADFILE=Void|String")
            contracts.Add("SHOW/CLOSE/REFRESH=Void")
            contracts.Add("NEXTEVENT=UIEvent;UIEvent|@Timeout")
            contracts.Add("SHOWTOOLTIP=Void|UIEvent|String")
            contracts.Add("SHOWDIALOG=String|String|String;String|String|String|String;String|String|String|String|String;String|String|String|String|String|Boolean;String|String|String|String|String|Boolean|Boolean")
            contracts.Add("SHOWSECRET=String?|String|String;String?|String|String|String;String?|String|String|String|Boolean;String?|String|String|String|Boolean|Boolean")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "UIELEMENT" Then
            Dim contracts = New List(Of String)()
            contracts.Add("ADD=Void|@Element")
            contracts.Add("REMOVE=Boolean|@Element")
            contracts.Add("FIND=UIElement|String")
            contracts.Add("BIND=Void|@Reference|String;Void|@Reference|String|String;Void|@Reference|String|Boolean;Void|@Reference|String|String|Boolean")
            contracts.Add("BINDROWS=Void|@Reference|String")
            contracts.Add("BINDITEMS=Void|@Reference|String|String")
            contracts.Add("BINDQUERY=Void|Database|DBQuery;Void|Database|DBQuery|@Timeout")
            contracts.Add("BINDEDITABLEQUERY=Void|Database|DBQuery|DBTable|String[];Void|Database|DBQuery|DBTable|String[]|@Timeout")
            contracts.Add("PROPOSEEDIT=UIEvent|Integer|Integer|String")
            contracts.Add("COMMITEDIT=Boolean|UIEvent;Boolean|UIEvent|DBValue")
            contracts.Add("BINDDETAIL=Void|@Element|String[]|String[]")
            contracts.Add("BINDFORM=Void|@Element|Dictionary(Of String,String)")
            contracts.Add("BEGININSERT=Void|UIEvent")
            contracts.Add("RELOADFORM=Void")
            contracts.Add("COMMITFORM=Boolean")
            contracts.Add("PROPOSEINSERT=UIEvent")
            contracts.Add("PROPOSEDELETE=UIEvent|Integer")
            contracts.Add("INSERTRECORD=Boolean|UIEvent|Dictionary(Of String,DBValue)")
            contracts.Add("DELETERECORD=Boolean|UIEvent")
            contracts.Add("UNBIND=Boolean|String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "UICANVAS" Then
            Dim contracts = New List(Of String)()
            contracts.Add("CLEAR/LOAD/LOADWEBPAGE/LOADHTML/SAVE=Void|String")
            contracts.Add("DRAWLINE=Void|@Number|@Number|@Number|@Number|String;Void|@Number|@Number|@Number|@Number|String|@Number")
            contracts.Add("DRAWRECTANGLE/DRAWELLIPSE=Void|@Number|@Number|@Number|@Number|String;Void|@Number|@Number|@Number|@Number|String|Boolean;Void|@Number|@Number|@Number|@Number|String|Boolean|@Number")
            contracts.Add("DRAWPOLYGON=Void|@NumberArray|@NumberArray|String;Void|@NumberArray|@NumberArray|String|Boolean;Void|@NumberArray|@NumberArray|String|Boolean|@Number")
            contracts.Add("DRAWPOLYLINE=Void|@NumberArray|@NumberArray|String;Void|@NumberArray|@NumberArray|String|@Number")
            contracts.Add("DRAWTEXT=Void|String|@Number|@Number|@Number|String;Void|String|@Number|@Number|@Number|String|String")
            contracts.Add("DRAWIMAGE=Void|UICanvas|@Number|@Number;Void|UICanvas|@Number|@Number|@Number|@Number")
            contracts.Add("CLOSEWEBPAGE/RESETTRANSFORM/PUSHTRANSFORM/POPTRANSFORM=Void")
            contracts.Add("RESIZE=Void|Integer|Integer;Void|Integer|Integer|Boolean")
            contracts.Add("TRANSLATE/SCALE=Void|@Number|@Number")
            contracts.Add("ROTATE=Void|@Number")
            contracts.Add("CLONE=UICanvas")
            contracts.Add("GETPIXEL=String|Integer|Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MAP" Then
            Dim contracts = New List(Of String)()
            contracts.Add("CREATE=MapView|Integer|Integer")
            contracts.Add("ATTACH=MapView|UICanvas")
            contracts.Add("PROJECT=Double[]|@Number|@Number|String|String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MAPVIEW" Then
            Dim contracts = New List(Of String)()
            contracts.Add("ADDGEOJSON=MapLayer|String|JsonValue;MapLayer|String|JsonValue|String")
            contracts.Add("LOADGEOJSON=MapLayer|String|String;MapLayer|String|String|String")
            contracts.Add("LAYER=MapLayer|String")
            contracts.Add("REMOVELAYER=Boolean|String")
            contracts.Add("MOVELAYER=Void|String|Integer")
            contracts.Add("SETPROJECTION/SETBASEMAP/SETBACKGROUND/SAVELEAFLET=Void|String")
            contracts.Add("SETTILEBASEMAP=Void|String|String;Void|String|String|String")
            contracts.Add("SETVIEW=Void|@Number|@Number|@Number")
            contracts.Add("FITLAYERS/RENDER/CLEARSELECTION=Void")
            contracts.Add("FITBOUNDS=Void|@Number|@Number|@Number|@Number")
            contracts.Add("PAN=Void|@Number|@Number")
            contracts.Add("ZOOMBY=Void|@Number;Void|@Number|@Number|@Number")
            contracts.Add("COORDINATETOSCREEN/SCREENTOCOORDINATE=Double[]|@Number|@Number")
            contracts.Add("SELECT=JsonValue|@Number|@Number;JsonValue|@Number|@Number|@Number")
            contracts.Add("LEAFLETHTML=String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MAPLAYER" Then
            Dim contracts = New List(Of String)()
            contracts.Add("SETSTYLE=Void|String|String|@Number|@Number")
            contracts.Add("SETFEATURESTYLE=Void|Integer|String|String|@Number|@Number")
            contracts.Add("CLEARFEATURESTYLE=Void|Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "INFERENCECONVERSATION" Then
            Dim contracts = New List(Of String)()
            contracts.Add("ASK=JsonValue|String;JsonValue|String|Integer")
            contracts.Add("ASKJSON=JsonValue|String|JsonValue;JsonValue|String|JsonValue|Integer")
            contracts.Add("ASKWITHTOOLS=JsonValue|String|MCPServer|String[];JsonValue|String|MCPServer|String[]|Integer")
            contracts.Add("STREAM=InferenceStream|String;InferenceStream|String|Integer")
            contracts.Add("RESET=Void")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "INFERENCESTREAM" Then
            Dim contracts = New List(Of String)()
            contracts.Add("READ=String?")
            contracts.Add("CLOSE=Void")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "MCPSERVER" Then
            Dim contracts = New List(Of String)()
            contracts.Add("CLOSE=Void")
            contracts.Add("LISTTOOLS=MCPTool[]")
            contracts.Add("LISTPROMPTS/LISTSKILLS=MCPPrompt[]")
            contracts.Add("LISTRESOURCES=MCPResource[]")
            contracts.Add("CALL/GETPROMPT=JsonValue|String;JsonValue|String|@Json")
            contracts.Add("CALLTEXT=String|String;String|String|@Json")
            contracts.Add("READRESOURCE=JsonValue|String")
            contracts.Add("CALLBINARY=BinaryData|String;BinaryData|String|@Json;BinaryData|String|Integer;BinaryData|String|@Json|Integer")
            contracts.Add("READRESOURCEBINARY=BinaryData|String;BinaryData|String|Integer")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "BINARYDATA" Then
            Dim contracts = New List(Of String)()
            contracts.Add("SAVE=Void|String")
            contracts.Add("TOCANVAS=UICanvas")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "HTTPRESPONSE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("HEADERVALUES=String[]|String")
            contracts.Add("QUERYVALUES=Dictionary(Of String,String[])")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBVALUE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("TOINT=Integer")
            contracts.Add("TODBL=Double")
            contracts.Add("TOSTR=String")
            contracts.Add("TOBOOL=Boolean")
            contracts.Add("TODATETIME=DateTime")
            contracts.Add("TODURATION=Duration")
            contracts.Add("TOBYTES=Integer[]")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBQUERY" Then
            Dim contracts = New List(Of String)()
            contracts.Add("WHERE=DBQuery|DBExpr;DBQuery|String|String|DBValue")
            contracts.Add("WHERENULL/ALIAS=DBQuery|String")
            contracts.Add("ORDERBY=DBQuery|@StringOrExpr;DBQuery|@StringOrExpr|Boolean")
            contracts.Add("PROJECT=DBQuery|String[]")
            contracts.Add("LIMIT=DBQuery|Integer;DBQuery|Integer|Integer")
            contracts.Add("ALLROWS=DBQuery")
            contracts.Add("INNERJOIN/LEFTJOIN=DBQuery|String|String|String|String")
            contracts.Add("PROJECTAS=DBQuery|@StringOrExpr|String")
            contracts.Add("GROUPBY=DBQuery|@Columns")
            contracts.Add("HAVING=DBQuery|DBExpr")
            contracts.Add("AGGREGATE=DBQuery|String|String|String;DBQuery|String|String|String|Boolean")
            contracts.Add("WITH=DBQuery|String|DBQuery")
            contracts.Add("UNION/UNIONALL/INTERSECT/EXCEPT=DBQuery|DBQuery")
            contracts.Add("WINDOW=DBQuery|String|String|String|DBWindow;DBQuery|String|String|String|DBWindow|Integer;DBQuery|String|String|String|DBWindow|Integer|DBValue")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBEXPR" Then
            Dim contracts = New List(Of String)()
            contracts.Add("COMPARE=DBExpr|String|@ValueOrExpr")
            contracts.Add("AND/OR=DBExpr|DBExpr")
            contracts.Add("IN/NOTIN=DBExpr|DBValue[];DBExpr|DBQuery")
            contracts.Add("BETWEEN=DBExpr|@ValueOrExpr|@ValueOrExpr")
            contracts.Add("AGGREGATE=DBExpr|String;DBExpr|String|Boolean")
            contracts.Add("WINDOW=DBExpr|String|DBWindow;DBExpr|String|DBWindow|Integer;DBExpr|String|DBWindow|Integer|DBValue")
            contracts.Add("OVER=DBExpr|DBWindow")
            contracts.Add("NOT/ISNULL/ISNOTNULL/EXISTS/OUTER=DBExpr")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBWINDOW" Then
            Dim contracts = New List(Of String)()
            contracts.Add("PARTITIONBY=DBWindow|@Columns")
            contracts.Add("ORDERBY=DBWindow|String;DBWindow|String|Boolean")
            contracts.Add("ROWSBETWEEN=DBWindow|@NullableInteger|@NullableInteger")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBCOLUMN" Then
            Dim contracts = New List(Of String)()
            contracts.Add("WITHDEFAULT=DBColumn|DBValue")
            contracts.Add("IDENTITY=DBColumn")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBTABLE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("COLUMN=DBTable|DBColumn;DBTable|String|String;DBTable|String|String|Boolean;DBTable|String|String|Boolean|Integer")
            contracts.Add("PRIMARYKEY/UNIQUE=DBTable|@Columns")
            contracts.Add("FOREIGNKEY=DBTable|@Columns|String|@Columns;DBTable|@Columns|String|@Columns|String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DATABASE" Then
            Dim contracts = New List(Of String)()
            contracts.Add("CREATETABLE=Void|DBTable")
            contracts.Add("ADDCOLUMN=Void|String|DBColumn")
            contracts.Add("CREATEINDEX=Void|String|String|@Columns;Void|String|String|@Columns|Boolean")
            contracts.Add("DROPTABLE=Void|String")
            contracts.Add("DROPCOLUMN/RENAMETABLE/CLEARARRAYFORMULA=Void|String|String")
            contracts.Add("RENAMECOLUMN/SETSHAREDFORMULA/SETARRAYFORMULA=Void|String|String|String")
            contracts.Add("OPEN/CLOSE/RECALCULATE=Void")
            contracts.Add("CREATEWORKSHEET=Void|String;Void|String|String[]")
            contracts.Add("FORMATRANGE=Void|String|String|Dictionary(Of String,String)")
            contracts.Add("SELECT=List(Of Dictionary(Of String,DBValue))|DBQuery;List(Of Dictionary(Of String,DBValue))|DBQuery|Dictionary(Of String,String)")
            contracts.Add("SELECTONE=@Target|DBQuery;@Target|DBQuery|Dictionary(Of String,String)")
            contracts.Add("COUNT/DELETE=Integer|DBQuery")
            contracts.Add("EXISTS=Boolean|DBQuery")
            contracts.Add("INSERT=Integer|String|@Row;Integer|String|@MappedRow|Dictionary(Of String,String)")
            contracts.Add("INSERTMANY=Integer|String|@Rows;Integer|String|@MappedRows|Dictionary(Of String,String)")
            contracts.Add("UPDATE=Integer|DBQuery|@Row;Integer|DBQuery|@MappedRow|Dictionary(Of String,String)")
            contracts.Add("INSERTRETURNING=@Target|String|@Row|String[];@Target|String|@MappedRow|String[]|Dictionary(Of String,String)")
            contracts.Add("QUERYSQL=List(Of Dictionary(Of String,DBValue))|String;List(Of Dictionary(Of String,DBValue))|String|Dictionary(Of String,DBValue)")
            contracts.Add("EXECUTESQL=Integer|String;Integer|String|Dictionary(Of String,DBValue)")
            contracts.Add("TABLES=String[]")
            contracts.Add("COLUMNS=String[]|String")
            contracts.Add("MIGRATE=Boolean|DBMigration")
            contracts.Add("SCHEMAVERSION=Integer")
            contracts.Add("TABLEEXISTS=Boolean|String")
            Return LookupContract(name, contracts)
        End If
        If typeKey = "DBMIGRATION" Then
            Dim contracts = New List(Of String)()
            contracts.Add("CREATETABLE=DBMigration|DBTable")
            contracts.Add("ADDCOLUMN=DBMigration|String|DBColumn")
            contracts.Add("CREATEINDEX=DBMigration|String|String|@Columns;DBMigration|String|String|@Columns|Boolean")
            contracts.Add("DROPTABLE=DBMigration|String")
            contracts.Add("DROPCOLUMN/RENAMETABLE=DBMigration|String|String")
            contracts.Add("RENAMECOLUMN=DBMigration|String|String|String")
            Return LookupContract(name, contracts)
        End If
        Return ""
    End Function
    Function LookupContract(name As String, contracts As List(Of String)) As String
        Dim key = "/" & CompilerSyntax.NameKey(name) & "/"
        For Each contract In contracts
            Dim separator = InStr(contract, "=")
            If InStr("/" & Left(contract, separator - 1) & "/", key) > 0 Then
                Return Mid(contract, separator + 1, Len(contract) - separator)
            End If
        Next contract
        Return ""
    End Function

    Function HasMethod(typeName As String, name As String) As Boolean
        If CompilerSyntax.NameKey(typeName) = "MCPSERVER" Then
            Return PropertyType(typeName, name) = ""
        End If
        Return MethodSignature(typeName, name) <> ""
    End Function

    Function IsWritable(typeName As String, name As String) As Boolean
        Dim typeKey = CompilerSyntax.NameKey(typeName)
        Dim key = CompilerSyntax.NameKey(name)
        If typeKey = "UIWINDOW" Then
            Return key = "TITLE" Or key = "WIDTH" Or key = "HEIGHT" Or key = "RESPONSIVE" Or key = "TRACKRESIZE"
        End If
        If typeKey = "UIELEMENT" Then
            Dim writable = "|TEXT|ORIENTATION|CHECKED|ENABLED|VISIBLE|WIDTH|HEIGHT|ROW|COLUMN|ROWSPAN|COLUMNSPAN|SPACING|SELECTEDINDEX|ITEMS|COLUMNS|DATA|CANVAS|TRACKINPUT|RESPONSIVE|WRAP|"
            Return InStr(writable, "|" & key & "|") > 0
        End If
        If typeKey = "MAPVIEW" Then
            Return key = "BACKGROUND"
        End If
        If typeKey = "MAPLAYER" Then
            Return key = "VISIBLE" Or key = "OPACITY"
        End If
        Return False
    End Function

    Function SequenceElementType(typeName As String) As String
        If Len(typeName) >= 2 And Right(typeName, 2) = "[]" Then
            Return Left(typeName, Len(typeName) - 2)
        End If
        If Len(typeName) > 9 And CompilerSyntax.NameKey(Left(typeName, 8)) = "LIST(OF " And Right(typeName, 1) = ")" Then
            Return Mid(typeName, 9, Len(typeName) - 9)
        End If
        Return ""
    End Function

    Function ScalarType(typeName As String, enumValue As Boolean) As Boolean
        Dim types = "|Integer|Integer?|Double|String|String?|Boolean|DateTime|Duration|Integer[]|DBValue|Nothing|"
        Return enumValue Or InStr(types, "|" & typeName & "|") > 0
    End Function

    Function MatchType(expected As String, actual As String, firstArgReference As Boolean, rowArgEntity As Boolean, enumArgument As Boolean) As Boolean
        If expected = "@Number" Then
            Return actual = "Integer" Or actual = "Double"
        End If
        If expected = "@NumberArray" Then
            Return actual = "Integer[]" Or actual = "Double[]"
        End If
        If expected = "@Timeout" Then
            Return actual = "Duration" Or actual = "Integer" Or actual = "Double"
        End If
        If expected = "@NullableInteger" Then
            Return actual = "Integer?" Or actual = "Integer" Or actual = "Nothing"
        End If
        If expected = "@Element" Then
            Return actual = "UIElement" Or actual = "Nothing"
        End If
        If expected = "@Json" Then
            Return actual = "JsonValue" Or actual = "Nothing"
        End If
        If expected = "@Headers" Then
            Return actual = "Dictionary(Of String,String)" Or actual = "Nothing"
        End If
        If expected = "@Reference" Then
            Return firstArgReference
        End If
        If expected = "@Columns" Then
            Return actual = "String" Or actual = "String[]"
        End If
        If expected = "@StringOrExpr" Then
            Return actual = "String" Or actual = "DBExpr"
        End If
        If expected = "@ValueOrExpr" Then
            Return actual = "DBValue" Or actual = "DBExpr"
        End If
        If expected = "@Scalar" Then
            Return ScalarType(actual, enumArgument)
        End If
        If expected = "@Row" Then
            Return actual = "Dictionary(Of String,DBValue)" Or rowArgEntity
        End If
        If expected = "@MappedRow" Then
            Return rowArgEntity
        End If
        If expected = "@Rows" Or expected = "@MappedRows" Then
            Dim element = SequenceElementType(actual)
            If element = "" Then
                Return False
            End If
            Return rowArgEntity Or (expected = "@Rows" And element = "Dictionary(Of String,DBValue)")
        End If
        Return expected = actual
    End Function

    Function ResolveSignature(name As String, signatures As String, arguments As List(Of String), firstArgReference As Boolean, rowArgEntity As Boolean, enumArgument As Boolean, span As CompilerSyntax.SourceLocation) As String
        For Each signature In Split(signatures, ";")
            Dim fields = Split(signature, "|")
            If fields.Length = arguments.Count + 1 Then
                Dim matches = True
                For index As Integer = 0 To arguments.Count - 1
                    If Not MatchType(fields[index + 1], arguments[index], firstArgReference, rowArgEntity, enumArgument) Then
                        matches = False
                    End If
                Next index
                If matches Then
                    Return fields[0]
                End If
            End If
        Next signature
        CompilerSyntax.Fail(span, "'" & name & "' has incompatible argument types or count.")
        Return ""
    End Function

    Function CheckCreation(typeName As String, arguments As List(Of String), enumArgument As Boolean, span As CompilerSyntax.SourceLocation) As String
        Dim canonical = CanonicalType(typeName)
        Dim signatures = ""
        If canonical = "MCPServer" Then
            signatures = "MCPServer|String;MCPServer|String|@Headers"
        End If
        If canonical = "BinaryData" Then
            signatures = "BinaryData|String|String"
        End If
        If canonical = "UIWindow" Or canonical = "UIElement" Then
            signatures = canonical & "|String;" & canonical & "|String|String"
        End If
        If canonical = "UICanvas" Then
            signatures = "UICanvas|Integer|Integer"
        End If
        If canonical = "Database" Then
            signatures = "Database|String|String"
        End If
        If canonical = "DBQuery" Or canonical = "DBTable" Then
            signatures = canonical & "|String"
        End If
        If canonical = "DBExpr" Then
            signatures = "DBExpr|String;DBExpr|DBValue;DBExpr|DBQuery"
        End If
        If canonical = "DBWindow" Then
            signatures = "DBWindow"
        End If
        If canonical = "DBColumn" Then
            signatures = "DBColumn|String|String;DBColumn|String|String|Boolean;DBColumn|String|String|Boolean|Integer"
        End If
        If canonical = "DBMigration" Then
            signatures = "DBMigration|Integer|String"
        End If
        If canonical = "DBValue" Then
            signatures = "DBValue|@Scalar"
        End If
        If signatures = "" Then
            CompilerSyntax.Fail(span, typeName & " cannot be constructed directly.")
        End If
        Return ResolveSignature(typeName, signatures, arguments, False, False, enumArgument, span)
    End Function

    Function JsonMappedType(typeName As String) As Boolean
        If Right(typeName, 2) = "[]" Then
            Return JsonMappedType(Left(typeName, Len(typeName) - 2))
        End If
        Dim element = SequenceElementType(typeName)
        If element <> "" Then
            Return JsonMappedType(element)
        End If
        Dim dictionaryPrefix = "Dictionary(Of "
        If Left(typeName, Len(dictionaryPrefix)) = dictionaryPrefix Then
            Dim stringKeyPrefix = dictionaryPrefix & "String,"
            If Left(typeName, Len(stringKeyPrefix)) <> stringKeyPrefix Then
                Return False
            End If
            Return JsonMappedType(Mid(typeName, Len(stringKeyPrefix) + 1, Len(typeName) - Len(stringKeyPrefix) - 1))
        End If
        If Left(typeName, 12) = "KeyValuePair" Or typeName = "CsvTable" Or typeName = "DataSnapshot" Or typeName = "DataCursor" Or typeName = "Exception" Or typeName = "Void" Then
            Return False
        End If
        Return Not IsType(typeName)
    End Function

    Function CheckCall(typeName As String, name As String, arguments As List(Of String), targetType As String, targetEntity As Boolean, firstArgReference As Boolean, rowArgEntity As Boolean, enumTarget As Boolean, span As CompilerSyntax.SourceLocation) As String
        Dim canonical = CanonicalType(typeName)
        Dim nameKey = CompilerSyntax.NameKey(name)
        If PropertyType(typeName, name) <> "" Then
            CompilerSyntax.Fail(span, "Member '" & name & "' is not a method.")
        End If
        Dim acceptsTarget = canonical = "Database" And (nameKey = "SELECT" Or nameKey = "SELECTONE" Or nameKey = "QUERYSQL" Or nameKey = "INSERTRETURNING")
        If targetType <> "" And Not acceptsTarget Then
            CompilerSyntax.Fail(span, "'" & name & "' does not accept a type argument.")
        End If
        If canonical = "Database" And (nameKey = "SELECTONE" Or nameKey = "INSERTRETURNING") And targetType = "" Then
            CompilerSyntax.Fail(span, "'" & name & "' requires a result type argument (Of T).")
        End If
        If canonical = "Database" And nameKey = "SELECT" And arguments.Count = 2 And targetType = "" Then
            CompilerSyntax.Fail(span, "Select with a column-to-member mapping requires an entity projection.")
        End If
        Dim signatures = MethodSignature(typeName, name)
        If signatures = "" Then
            If canonical = "MCPServer" Then
                For Each argument In arguments
                    If Not JsonMappedType(argument) Then
                        CompilerSyntax.Fail(span, "Type '" & argument & "' cannot be mapped to JSON.")
                    End If
                Next argument
                Return "String"
            End If
            CompilerSyntax.Fail(span, typeName & " has no method '" & name & "'.")
        End If
        Dim result = ResolveSignature(typeName & "." & name, signatures, arguments, firstArgReference, rowArgEntity, enumTarget, span)
        If targetType = "" Then
            Return result
        End If

        Dim row = targetType
        If nameKey = "SELECT" Or nameKey = "QUERYSQL" Then
            row = SequenceElementType(targetType)
        End If
        If row = "" Or (Not targetEntity And row <> "Dictionary(Of String,DBValue)" And (Not ScalarType(row, enumTarget) Or row = "Nothing")) Then
            CompilerSyntax.Fail(span, "A database query projection requires a supported scalar, DBValue, dictionary, class or record type.")
        End If
        If arguments.Count = 2 And (nameKey = "SELECT" Or nameKey = "SELECTONE") And Not targetEntity Then
            CompilerSyntax.Fail(span, "A database column-to-member mapping requires an entity projection.")
        End If
        Return targetType
    End Function
End Module
