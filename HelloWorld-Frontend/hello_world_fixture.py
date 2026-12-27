"""Optional local wire-contract fixture, NOT the MSUO backend or a replacement for it."""
import json
import secrets
from http.server import BaseHTTPRequestHandler, HTTPServer
import sys

class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        try:
            assert self.path == '/Ingress'
            assert self.headers.get('Page') == 'Authenticate'
            # Second successful signup after sign-out must also be unauthenticated.
            assert self.headers.get('Authorization') is None
            assert self.headers.get('Content-Type').startswith('application/json')
            payload = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
            assert payload['Metadata'] == {'id': 'SignUp', 'actions': ['SignUp']}
            data = payload['Data']
            assert data['id'] == 'SignUp' and data['type'] == 'RegistrationForm'
            assert data['children'] == {}
            assert set(data['value']) == {'E-Mail', 'Password'}
            assert set(payload) == {'Metadata', 'Data'}
            email, password = data['value']['E-Mail'], data['value']['Password']
            if email == 'hello@world' and password == 'HelloWorld!':
                result = {'id': 'MSUO-Response', 'type': 'Success',
                          'value': {'Message': 'HelloWorld signup successful!',
                                    'AuthToken': secrets.token_urlsafe(32),
                                    'E-Mail': email}, 'children': {}}
            else:
                result = {'id': 'MSUO-Response', 'type': 'Failure',
                          'value': {'Message': 'Use the demo email and password.'}, 'children': {}}
            status = 200
            print('PASS: wire contract; result=' + result['type'], flush=True)
        except (AssertionError, KeyError, ValueError, AttributeError, TypeError):
            status, result = 400, {'error': 'HelloWorld wire contract violation'}
            print('FAIL: wire contract mismatch', flush=True)
        body = json.dumps(result).encode()
        self.send_response(status)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers(); self.wfile.write(body)

if __name__ == '__main__':
    server = HTTPServer(('127.0.0.1', int(sys.argv[1]) if len(sys.argv)>1 else 0), Handler)
    print(server.server_port, flush=True)
    server.serve_forever()
