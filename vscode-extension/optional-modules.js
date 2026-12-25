'use strict';

const routine = (name, parameters, type, description, overloads = []) =>
    ({ name, kind: 'routine', parameters, type, description, overloads });
const math = [];
const number = 'value As Number';
const sample = 'values As numeric array or List';
function add(names, parameters, description, type = 'Double', overloads = []) {
    for (const name of names.split(' ')) math.push(routine(name, parameters, type, description, overloads));
}
add('Pi E Tau', [], 'Mathematical constant. Available through Import Math.');
add('Sqrt Abs Floor Ceiling Round Truncate', [number], 'Common scalar mathematical function with domain and finite-result checks.');
add('Min Max', ['a As Number', 'b As Number'], 'Returns the smaller or larger of two finite scalar values.');
add('Sin Cos Tan Asin Acos Atan Sinh Cosh Tanh', [number], 'Trigonometric or hyperbolic function. Angles are in radians.');
add('Exp Expm1 Log Log1p Log10 Log2', [number], 'Exponential or logarithmic function, with domain and finite-result checks.');
add('Erf Erfc Gamma LogGamma', [number], 'Special mathematical function with checked domain.');
add('Degrees Radians', [number], 'Converts between angular units.');
add('Atan2 Hypot Pow Beta', ['a As Number', 'b As Number'], 'Two-argument mathematical function.');
add('Root', [number, 'degree As Integer'], 'Calculates the specified root.');
add('Clamp', [number, 'minimum As Number', 'maximum As Number'], 'Restricts a value to an inclusive interval.');
add('Sum Mean Median Minimum Maximum GeometricMean HarmonicMean', [sample], 'Descriptive statistic for Integer or Double arrays and Lists.');
add('Variance StdDev', [sample], 'Sample statistic using n − 1 degrees of freedom.');
add('PopulationVariance PopulationStdDev', [sample], 'Population statistic using n degrees of freedom.');
add('Skewness Kurtosis', [sample], 'Bias-adjusted sample shape statistic. Kurtosis is excess kurtosis.');
add('Quantile', [sample, 'probability As Number'], 'Inclusive linearly interpolated quantile from 0 to 1.');
add('Percentile', [sample, 'percent As Number'], 'Inclusive linearly interpolated percentile from 0 to 100.');
const paired = ['x As numeric array or List', 'y As numeric array or List'];
add('Covariance PopulationCovariance Correlation Dot Slope Intercept', paired, 'Paired-sample statistic.');
add('LinearRegression', paired, 'Returns slope, intercept and coefficient of determination (R²) in that order.', 'Double[]');
add('Factorial', ['n As Integer'], 'Exact factorial with checked Integer overflow.', 'Integer');
add('Permutations Combinations', ['n As Integer', 'k As Integer'], 'Exact combinatorial count with checked Integer overflow.', 'Integer');
add('NormalPdf NormalCdf NormalQuantile', [number], 'Standard normal density, cumulative probability or inverse CDF.', 'Double',
    [[number, 'mean As Number', 'standardDeviation As Number']]);
add('StudentTPdf StudentTCdf ChiSquarePdf ChiSquareCdf', [number, 'degreesOfFreedom As Number'], 'Density or cumulative distribution function.');
add('BinomialPmf BinomialCdf', ['k As Integer', 'n As Integer', 'probability As Number'], 'Binomial mass or cumulative probability.');
add('PoissonPmf PoissonCdf', ['k As Integer', 'lambda As Number'], 'Poisson mass or cumulative probability.');

const prefix = ['provider As String', 'model As String', 'token As String'];
const endpoint = ['provider As String', 'endpoint As String', 'model As String', 'token As String'];
const inference = [];
for (const [suffix, parameters] of [['', prefix], ['At', endpoint]]) {
    const query = [...parameters, 'prompt As String'];
    inference.push(routine('Query' + suffix, query, 'String', 'Sends a prompt using OpenAI, OpenAI Responses, compatible, Anthropic or Gemini inference and returns the generated text.', [[...query, 'system As String']]));
    const chat = [...parameters, 'messages As JsonValue'];
    inference.push(routine('Chat' + suffix, chat, 'JsonValue', 'Sends role/content messages and returns text, usage, finish reason and raw response. Requires Import Inference.', [[...chat, 'maxTokens As Integer']]));
    const tools = [...chat, 'server As MCPServer', 'allowedTools As String[]'];
    inference.push(routine('ChatWithTools' + suffix, tools, 'JsonValue', 'Allows the model to call only the explicitly listed tools from the supplied MCP server. Returns a normalised response and tool call records.', [[...tools, 'maxTokens As Integer']]));
    inference.push(routine('Stream' + suffix, query, 'InferenceStream', 'Opens a live response stream. Read returns the next text delta or Nothing at completion.',
        [[...query, 'system As String'], chat, [...chat, 'maxTokens As Integer']]));
    const queryJson = [...query, 'schema As JsonValue'];
    inference.push(routine('QueryJson' + suffix, queryJson, 'JsonValue', 'Requests and validates a JSON value using a structured output schema.', [[...queryJson, 'system As String']]));
    const chatJson = [...chat, 'schema As JsonValue'];
    inference.push(routine('ChatJson' + suffix, chatJson, 'JsonValue', 'Requests and validates a structured JSON response from conversation messages.', [[...chatJson, 'maxTokens As Integer']]));
    inference.push(routine('Conversation' + suffix, parameters, 'InferenceConversation', 'Creates a conversation that retains committed turns, optionally with a system instruction.', [[...parameters, 'system As String']]));
    inference.push(routine('RestoreConversation' + suffix, [...parameters, 'history As JsonValue'], 'InferenceConversation', 'Restores portable conversation history using the supplied provider and credential.'));
    const modelParameters = parameters.filter(parameter => parameter !== 'model As String');
    inference.push(routine('Models' + suffix, modelParameters, 'JsonValue', 'Discovers and normalises the available provider models, including pagination.'));
}

const localModel = ['model As String'];
const localDevice = 'device As String';
const localQuery = [...localModel, 'prompt As String'];
const localChat = [...localModel, 'messages As JsonValue'];
const localChatOverloads = [[...localChat, localDevice], [...localChat, 'maxTokens As Integer'],
    [...localChat, localDevice, 'maxTokens As Integer']];
const deviceHelp = 'Choose Auto (default), CPU, GPU or NPU. An explicit device requires a compatible model variant on that device.';
inference.push(routine('LocalHardware', [], 'JsonValue', 'Discovers the local architecture and inference execution providers, including their availability and registration status.'));
inference.push(routine('LocalPrepare', [], 'JsonValue', 'Explicitly downloads and registers local hardware execution providers, which can change installed Windows ML components. Omit the provider to prepare all discovered providers or specify an exact name from LocalHardware, such as WebGpuExecutionProvider. Registration may need to be repeated when a new inference worker starts.',
    [['provider As String']]));
inference.push(routine('LocalModels', [], 'JsonValue', 'Discovers local model aliases, hardware variants, execution providers and cache status. Requires the local inference backend.'));
inference.push(routine('LocalDownload', localModel, 'JsonValue', 'Downloads a compatible model variant to the local cache and returns its descriptor. ' + deviceHelp,
    [[...localModel, localDevice]]));
inference.push(routine('LocalQuery', localQuery, 'String', 'Runs a prompt locally with the selected cached model. Download the model first using LocalDownload. ' + deviceHelp,
    [[...localQuery, localDevice]]));
inference.push(routine('LocalChat', localChat, 'JsonValue', 'Runs role/content messages locally using a cached model. Returns a normalised response with a local hardware and execution-provider descriptor. ' + deviceHelp,
    localChatOverloads));
inference.push(routine('LocalStream', localChat, 'InferenceStream', 'Streams a response locally from a cached model. Read returns the next delta or Nothing at completion. ' + deviceHelp,
    localChatOverloads));

const credentialName = 'name As String';
const credentials = [
    routine('Read', [credentialName], 'String?', 'Reads a secret from Windows Credential Manager or the Linux Secret Service. Returns Nothing if none is saved with this name. Raises an exception if the store is locked or unavailable.'),
    routine('Save', [credentialName, 'secret As String'], 'Void', 'Saves a secret of up to 2,560 bytes for the signed-in user, and replaces any with the same name. Other programs that the user runs can read it.'),
    routine('Remove', [credentialName], 'Boolean', 'Removes a saved secret. Returns False if there was none with this name.')
];

const modules = {
    math: { name: 'Math', fileName: '<GeoBasic>/Math.bas', declarations: math, imports: [], scopes: [], variables: [] },
    inference: { name: 'Inference', fileName: '<GeoBasic>/Inference.bas', declarations: inference, imports: [], scopes: [], variables: [] },
    map: { name: 'Map', fileName: '<GeoBasic>/Map.bas', declarations: [
        routine('Create', ['width As Integer', 'height As Integer'], 'MapView', 'Creates a map with its own UICanvas drawing surface.'),
        routine('Attach', ['canvas As UICanvas'], 'MapView', 'Creates a map using an existing toolkit-neutral UICanvas.'),
        routine('Project', ['x As Number', 'y As Number', 'sourceCRS As String', 'targetCRS As String'], 'Double[]',
            'Transforms a longitude/latitude or easting/northing coordinate pair. Supports WGS84 (EPSG:4326), Web Mercator (EPSG:3857), British National Grid (EPSG:27700) and WGS84 UTM (EPSG:32601–32660, 32701–32760).')
    ], imports: [], scopes: [], variables: [] },
    credentials: { name: 'Credentials', fileName: '<GeoBasic>/Credentials.bas', declarations: credentials, imports: [], scopes: [], variables: [] }
};

function bundledModule(name) {
    const key = name?.toLowerCase();
    return Object.hasOwn(modules, key) ? modules[key] : undefined;
}

const bundledModuleNames = Object.values(modules).map(module => module.name);
module.exports = { bundledModule, bundledModuleNames };
