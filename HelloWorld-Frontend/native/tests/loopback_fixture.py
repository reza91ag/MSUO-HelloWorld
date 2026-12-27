"""Local synthetic verification server, not an MSUO kernel."""
import json
from http.server import BaseHTTPRequestHandler, HTTPServer
import sys

class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        try:
            assert self.path == '/ingress'
            assert self.headers.get('page') == 'page1'
            assert self.headers.get('auth-token') == 'fixture-token'
            assert self.headers.get('Content-Type') == 'application/json'
            payload = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
            trigger = payload['data']['id']
            if trigger == 'refresh':
                assert payload['metadata'] == {'id':'refresh','actions':['Fixture.Refresh']}
                result = {'data': {'id':'balance','type':'number','value':42}}
            elif trigger == 'customTrigger':
                assert payload['metadata']['id'] == 'customTrigger'
                action, = payload['metadata']['actions']
                if action == 'Fixture.Custom':
                    result = {'data': {'id':'unmapped','type':'custom','value':'hello'}}
                elif action in ('custom', 'Custom', 'CUSTOM'):
                    # The ID exists, yet the explicit custom marker wins.
                    result = {'data': {'id':'balance','type':action,
                                       'value': {'AuthToken':'fixture-only'},
                                       'children': {'not':'a DUP'}}}
                elif action == 'Fixture.Unknown':
                    result = {'id':'unmapped','type':'Success',
                              'value': {'AuthToken':'fixture-only'}, 'children': {}}
                elif action == 'Fixture.NoId':
                    result = {'message':'arbitrary payload','nested': [1, {'ok':True}]}
                elif action == 'Fixture.InvalidKnown':
                    result = {'data': {'id':'balance','type':'number','value':{'invalid':True}, 'children': {}}}
                elif action == 'Fixture.Failed':
                    result = {'error':'fixture failure'}
                    self.send_error(500)
                    return
                else:
                    raise AssertionError('Unknown custom test action')
            else:
                raise AssertionError('Unknown trigger')
            status = 200
        except (AssertionError, KeyError, ValueError):
            status, result = 400, {'error':'wire contract violation'}
        body = json.dumps(result).encode()
        self.send_response(status)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

if __name__ == '__main__':
    server = HTTPServer(('127.0.0.1', int(sys.argv[1]) if len(sys.argv)>1 else 0), Handler)
    print(server.server_port, flush=True)
    server.serve_forever()
