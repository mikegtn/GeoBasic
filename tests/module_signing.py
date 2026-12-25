"""Signs modules with a throwaway key, so that tests can check modules before the publisher signs them.

    python tests/module_signing.py MODULES    signs every module in the folder and prints the public key

This cannot publish a module, because GeoBasic does not trust the key. It needs the openssl command.
"""
import base64
import hashlib
import json
import subprocess
import sys
import tempfile
from pathlib import Path


class ThrowawayKey:
    def __init__(self):
        self.private = self.openssl('ecparam', '-name', 'prime256v1', '-genkey', '-noout')
        self.public = base64.b64encode(self.openssl('pkey', '-pubout', '-outform', 'DER', input=self.private)).decode()

    @staticmethod
    def openssl(*arguments, input=None):
        return subprocess.run(['openssl', *arguments], input=input, check=True, capture_output=True).stdout

    def sign(self, statement):
        with tempfile.TemporaryDirectory() as folder:
            key = Path(folder) / 'key.pem'
            key.write_bytes(self.private)
            encoded = self.openssl('dgst', '-sha256', '-sign', str(key), input=statement)
        # OpenSSL writes a DER sequence of two integers. GeoBasic needs them as 32 bytes each.
        numbers, position = [], 2
        for _ in range(2):
            length = encoded[position + 1]
            numbers.append(int.from_bytes(encoded[position + 2:position + 2 + length], 'big'))
            position += 2 + length
        return base64.b64encode(b''.join(number.to_bytes(32, 'big') for number in numbers)).decode()

    def sign_modules(self, folder):
        for path in Path(folder).iterdir():
            if path.is_dir() and not path.name.startswith('.'):
                version = json.loads((path / 'module.json').read_text(encoding='utf-8'))['version']
                digest = hashlib.sha256((path / f'{path.name}.bas').read_bytes()).hexdigest()
                signature = self.sign(f'GeoBasic module 1\n{path.name}\n{version}\n{digest}\n'.encode())
                (path / 'module.sig').write_text(signature + '\n', encoding='ascii')


if __name__ == '__main__':
    signer = ThrowawayKey()
    signer.sign_modules(sys.argv[1])
    print(signer.public)
