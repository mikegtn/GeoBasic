"""Local inference session backed by the official Foundry Local SDK.

Stdin carries one JSON request per line. Stdout carries only protocol events; the SDK's
native diagnostic stream is redirected before importing it.
"""

import json
import os
import platform
import sys
from importlib import metadata


class BridgeFailure(Exception):
    """An actionable diagnostic that is safe to return to the program."""

    def __init__(self, message, recoverable=True):
        super().__init__(message)
        self.recoverable = recoverable


def protocol_output():
    output = os.fdopen(os.dup(sys.stdout.fileno()), 'w', encoding='utf-8', buffering=1)
    os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
    if sys.platform == 'win32':
        import ctypes
        import msvcrt
        # Native WinML logging can use the Win32 handle rather than Python's descriptor.
        ctypes.windll.kernel32.SetStdHandle(-11, ctypes.c_void_p(msvcrt.get_osfhandle(sys.stderr.fileno())))
    return output


def descriptor(variant):
    info = variant.info
    runtime = info.runtime
    return {
        'alias': variant.alias,
        'modelId': variant.id,
        'device': str(runtime.device_type) if runtime is not None and runtime.device_type is not None else None,
        'executionProvider': runtime.execution_provider if runtime is not None else None,
        'cached': variant.is_cached,
        'fileSizeMb': info.file_size_mb,
        'contextLength': info.context_length,
        'task': info.task,
        'license': info.license,
    }


def available_variants(manager, model_name, device, cached_only):
    catalog = manager.catalog
    model = catalog.get_model(model_name) or catalog.get_model_variant(model_name)
    if model is None:
        raise BridgeFailure('Local model was not found in the compatible catalog. Use Inference.LocalModels().')
    # The SDK lists variants in hardware preference order. Generation restricts
    # that order to already-downloaded variants, even when demanding an accelerator.
    variants = [variant for variant in model.variants
                if variant.info.runtime is not None
                and str(variant.info.runtime.device_type) in ('CPU', 'GPU', 'NPU')
                and (device == 'AUTO' or str(variant.info.runtime.device_type) == device)]
    if not variants:
        raise BridgeFailure('No compatible model variant is available for the requested device. Inspect LocalHardware and LocalModels.')
    if cached_only:
        variants = [variant for variant in variants if variant.is_cached]
        if not variants:
            raise BridgeFailure('The requested device has no cached model variant. Call Inference.LocalDownload first.')
    return variants


def sdk_version():
    package = 'foundry-local-sdk-winml' if sys.platform == 'win32' else 'foundry-local-sdk'
    try:
        return metadata.version(package)
    except metadata.PackageNotFoundError:
        raise BridgeFailure('Install the official ' + package + ' Python package and set GEOBASIC_INFERENCE_PYTHON.') from None


def providers(manager):
    try:
        return [{'name': provider.name, 'registered': provider.is_registered}
                for provider in manager.discover_eps()]
    except Exception:
        if sys.platform == 'win32':
            raise
        # SDK builds without execution-provider management can still enumerate
        # compatible model variants and execute with their native providers.
        return None


def prepare(manager, requested):
    available = providers(manager)
    if available is None:
        raise BridgeFailure('This Foundry Local SDK build does not support execution provider preparation.')
    selected = available if requested is None else [provider for provider in available
                                                       if provider['name'].casefold() == requested.casefold()]
    if requested is not None and not selected:
        raise BridgeFailure('Execution provider not found. Use Inference.LocalHardware() to discover provider names.')
    pending = [provider['name'] for provider in selected if not provider['registered']]
    if not pending:
        return {'success': True, 'status': 'AlreadyRegistered', 'registeredProviders': [],
                'failedProviders': [], 'providers': available}
    result = manager.download_and_register_eps(pending)
    return {'success': result.success, 'status': result.status,
            'registeredProviders': result.registered_eps, 'failedProviders': result.failed_eps,
            'providers': providers(manager)}


def load_variant(variants):
    # Auto may try another cached variant on failed load. Explicit requests
    # consider only variants of that device, selected by available_variants.
    for variant in variants:
        try:
            variant.load()
            if variant.is_loaded:
                return variant
        except Exception:
            pass
        try:
            if variant.is_loaded:
                variant.unload()
        except Exception:
            # Do not try another provider if the previous native model cleanup failed.
            raise BridgeFailure('Could not safely release the failed local model.', recoverable=False) from None
    raise BridgeFailure('Local model could not be loaded on the requested or cached compatible device. Check the execution provider and available memory.')


def generate(manager, request, emit):
    variants = available_variants(manager, request['model'], request['device'], cached_only=True)
    variant = load_variant(variants)
    operation = request['operation']
    try:
        client = variant.get_chat_client()
        if client.model_id != variant.id:
            raise BridgeFailure('The SDK loaded an unexpected local model variant.')
        client.settings.max_tokens = request['maxTokens']
        emit('metadata', {**descriptor(variant), 'requestedDevice': request['device']})
        if operation == 'stream':
            for chunk in client.complete_streaming_chat(request['messages']):
                emit('chunk', chunk.model_dump(mode='json', exclude_none=True))
        else:
            response = client.complete_chat(request['messages']).model_dump(mode='json', exclude_none=True)
    finally:
        variant.unload()
    # Transfer completion only after the model call has finished and it is unloaded.
    if operation == 'stream':
        emit('done', None)
    else:
        emit('chat', response)


def dispatch(manager, request, version, emit):
    operation = request['operation']
    if operation == 'hardware':
        machine = platform.machine().lower()
        architecture = {'amd64': 'x64', 'x86_64': 'x64', 'aarch64': 'arm64'}.get(machine, machine)
        available = providers(manager)
        emit('result', {'platform': sys.platform, 'architecture': architecture, 'sdkVersion': version,
                        'backend': 'Foundry Local WinML' if sys.platform == 'win32' else 'Foundry Local',
                        'providers': available or [], 'providerManagementAvailable': available is not None})
    elif operation == 'prepare':
        emit('result', prepare(manager, request.get('provider')))
    elif operation == 'models':
        emit('result', [{'alias': model.alias, 'variants': [descriptor(variant) for variant in model.variants]}
                        for model in manager.catalog.list_models()])
    elif operation == 'download':
        variant = available_variants(manager, request['model'], request['device'], cached_only=False)[0]
        if not variant.is_cached:
            variant.download()
        if not variant.is_cached:
            raise BridgeFailure('The model download did not finish successfully.')
        emit('result', descriptor(variant))
    elif operation in ('query', 'chat', 'stream'):
        generate(manager, request, emit)
    else:
        raise BridgeFailure('Unsupported local inference operation.')


def main():
    with protocol_output() as output:
        def emit(kind, data):
            output.write('event: ' + kind + '\ndata: ' + json.dumps(data, ensure_ascii=True, allow_nan=False) + '\n\n')
            output.flush()

        try:
            version = sdk_version()
            from foundry_local_sdk import Configuration, FoundryLocalManager
            cache = os.environ.get('GEOBASIC_INFERENCE_CACHE')
            options = {'app_name': 'GeoBasic', 'log_level': 'error'}
            if cache:
                options['model_cache_dir'] = os.path.abspath(cache)
            FoundryLocalManager.initialize(Configuration(**options))
        except ImportError:
            emit('error', {'message': 'The Foundry Local Python SDK is unavailable or incompatible. Install the optional SDK and set GEOBASIC_INFERENCE_PYTHON.'})
            return
        except BridgeFailure as failure:
            emit('error', {'message': str(failure)})
            return
        except Exception:
            emit('error', {'message': 'Foundry Local failed during initialization. Check the SDK, execution provider, model cache and available memory.'})
            return

        # Execution-provider registration belongs to the SDK's native process.
        # Retain that session between operations; the owner closes the pipe when
        # idle or terminates the process on cancellation or interrupted streams.
        for line in sys.stdin:
            operation = 'request'
            try:
                request = json.loads(line)
                operation = request['operation']
                dispatch(FoundryLocalManager.instance, request, version, emit)
            except BridgeFailure as failure:
                emit('error', {'message': str(failure), 'recoverable': failure.recoverable})
                if not failure.recoverable:
                    return
            except Exception:
                # SDK errors can contain prompts and paths. Return the operation
                # stage and a bounded diagnostic, then discard the native session.
                emit('error', {'message': 'Foundry Local failed during ' + operation + '. Check the SDK, execution provider, model cache and available memory.'})
                return


if __name__ == '__main__':
    main()
