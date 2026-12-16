#!/usr/bin/env python3
"""Loopback relay: T3 Code citation -> @bot (Grok Bot webhook) or @dots (agent-inbox).

Accepts POST /cite only from the T3 desktop page (Origin t3code://app) on
127.0.0.1. The body's "agent" picks the destination (default "bot"):

- bot: reads the webhook URL/Authorization from ~/.config/grokbot/webhook.env
  per request (never logged or echoed), adds the envelope fields and forwards
  once.
- dots (and later duet, muse): hands the citation to agent-inbox on the T3
  Code host over SSH (`ssh INBOX_HOST ~/.local/bin/agent-inbox <agent>`, JSON
  on stdin, kind "cite"; the host comes from inbox_host()). agent-inbox keys the run by messageId, so a retry
  never wakes the agent twice. It refuses agents that are not set up yet.

Repeats of the same agent+citation+instruction within DEDUPE_SECONDS are
acknowledged without resending.
"""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import datetime
import hashlib
import json
import os
import re
import shutil
import socket
import subprocess
import threading
import time
import urllib.error
import urllib.request

HOST, PORT = '127.0.0.1', int(os.environ.get('T3_BOT_CITE_PORT', '47811'))
ALLOWED_ORIGINS = {'t3code://app'}
# Testing only: e.g. a T3 web client on http://127.0.0.1:<port>. Unset in the LaunchAgent.
ALLOWED_ORIGINS |= {o.strip() for o in os.environ.get('T3_BOT_CITE_EXTRA_ORIGINS', '').split(',')
                    if re.match(r'^http://127\.0\.0\.1:\d+$', o.strip())}
CONFIG = os.path.expanduser('~/.config/grokbot/webhook.env')
if os.name == 'nt':
    _logdir = os.path.join(os.environ.get('LOCALAPPDATA', os.path.expanduser('~')), 't3-bot-cite')
    os.makedirs(_logdir, exist_ok=True)
    LOG = os.path.join(_logdir, 'relay.log')
elif os.sys.platform.startswith('linux'):
    _logdir = os.path.join(os.environ.get('XDG_STATE_HOME', os.path.expanduser('~/.local/state')), 't3-bot-cite')
    os.makedirs(_logdir, mode=0o700, exist_ok=True)
    LOG = os.path.join(_logdir, 'relay.log')
else:
    LOG = os.path.expanduser('~/Library/Logs/t3-bot-cite.log')
MAX_BODY = 64 * 1024
AGENTS = {'bot', 'dots', 'duet', 'muse'}


def inbox_host():
    """The T3 Code host that runs agent-inbox (an ssh config alias with key login)."""
    if os.environ.get('T3_CITE_INBOX_HOST'):
        return os.environ['T3_CITE_INBOX_HOST']
    try:
        with open(os.path.expanduser('~/.config/t3-bot-cite/inbox-host'), encoding='utf-8') as fh:
            return fh.readline().strip() or 't3-host'
    except OSError:
        return 't3-host'


INBOX_HOST = inbox_host()
INBOX_COMMAND = os.environ.get('T3_CITE_INBOX_COMMAND', '~/.local/bin/agent-inbox')
REFUSED = 3
DEDUPE_SECONDS = 120
_seen = {}
_lock = threading.Lock()


def log(event, **fields):
    line = json.dumps({'at': now(), 'event': event, **fields})
    try:
        with open(LOG, 'a', encoding='utf-8') as fh:
            fh.write(line + '\n')
    except OSError:
        pass


def now():
    return datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')


def load_config():
    values = {}
    with open(CONFIG, encoding='utf-8') as fh:
        for line in fh:
            m = re.match(r'^\s*(?:export\s+)?(GROKBOT_WEBHOOK_(?:URL|AUTH))\s*=\s*(.*?)\s*$', line)
            if m:
                v = m.group(2)
                if len(v) >= 2 and v[0] == v[-1] and v[0] in '"\'':
                    v = v[1:-1]
                values[m.group(1)] = v
    url, auth = values.get('GROKBOT_WEBHOOK_URL', ''), values.get('GROKBOT_WEBHOOK_AUTH', '')
    bad = re.compile(r'[\x00-\x1f\x7f]')
    if not re.match(r'^https://\S+$', url) or not auth or auth.startswith('PASTE_') or bad.search(url + auth):
        raise ValueError('Missing or invalid webhook config: ~/.config/grokbot/webhook.env')
    return url, auth


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def forward(payload):
    url, auth = load_config()
    req = urllib.request.Request(url, data=json.dumps(payload).encode('utf-8'), method='POST',
                                 headers={'Content-Type': 'application/json', 'Authorization': auth})
    opener = urllib.request.build_opener(NoRedirect)
    try:
        with opener.open(req, timeout=20) as resp:
            return resp.status
    except urllib.error.HTTPError as error:
        return error.code


def ssh_binary():
    found = shutil.which('ssh')
    if found:
        return found
    for path in (r'C:\Windows\System32\OpenSSH\ssh.exe', '/usr/bin/ssh'):
        if os.path.exists(path):
            return path
    raise OSError('ssh is not installed')


def hand_off(agent, handoff):
    """Run agent-inbox on INBOX_HOST. Returns (status, error-or-None)."""
    command = [ssh_binary(), '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=15', INBOX_HOST,
               '%s %s' % (INBOX_COMMAND, agent)]
    flags = getattr(subprocess, 'CREATE_NO_WINDOW', 0)
    result = subprocess.run(command, input=json.dumps(handoff, ensure_ascii=False).encode('utf-8'),
                            capture_output=True, timeout=150, check=False, creationflags=flags)
    if result.returncode == 0:
        return 'sent', None
    # The first stderr line that is not an ssh banner/warning ("** ...") is agent-inbox's reason.
    reason = next((line.strip() for line in result.stderr.decode('utf-8', 'replace').splitlines()
                   if line.strip() and not line.startswith('**')), '')
    if result.returncode == REFUSED:
        return 'refused', reason or 'refused by agent-inbox'
    return 'failed', reason or 'agent-inbox exit %d' % result.returncode


def text(value, limit):
    if not isinstance(value, str) or not value.strip() or len(value) > limit:
        raise ValueError
    return value


class Handler(BaseHTTPRequestHandler):
    server_version = 't3-bot-cite'

    def log_message(self, *args):
        pass

    def _origin_ok(self):
        return (self.headers.get('Origin') in ALLOWED_ORIGINS
                and self.headers.get('Host') in ('%s:%d' % (HOST, PORT), 'localhost:%d' % PORT))

    def _send(self, status, body):
        data = json.dumps(body).encode()
        self.send_response(status)
        origin = self.headers.get('Origin')
        if origin in ALLOWED_ORIGINS:
            self.send_header('Access-Control-Allow-Origin', origin)
            self.send_header('Vary', 'Origin')
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_OPTIONS(self):
        if not self._origin_ok():
            log('rejected_preflight', origin=self.headers.get('Origin'))
            return self._send(403, {'ok': False, 'error': 'origin not allowed'})
        self.send_response(204)
        self.send_header('Access-Control-Allow-Origin', self.headers['Origin'])
        self.send_header('Access-Control-Allow-Methods', 'POST')
        self.send_header('Access-Control-Allow-Headers', 'Content-Type')
        self.send_header('Access-Control-Max-Age', '600')
        self.send_header('Access-Control-Allow-Private-Network', 'true')
        self.send_header('Vary', 'Origin')
        self.end_headers()

    def do_GET(self):
        if self.path == '/health':
            return self._send(200, {'ok': True})
        self._send(404, {'ok': False, 'error': 'not found'})

    def do_POST(self):
        if self.path != '/cite':
            return self._send(404, {'ok': False, 'error': 'not found'})
        if not self._origin_ok():
            log('rejected', origin=self.headers.get('Origin'), host=self.headers.get('Host'))
            return self._send(403, {'ok': False, 'error': 'origin not allowed'})
        try:
            size = int(self.headers.get('Content-Length', '0'))
            if size <= 0 or size > MAX_BODY:
                raise ValueError
            body = json.loads(self.rfile.read(size))
            agent = body.get('agent') or 'bot'
            if agent not in AGENTS:
                raise ValueError
            request = text(body.get('request'), 8000)
            thread_id = text(body.get('threadId'), 200)
            environment_id = text(body.get('environmentId'), 200)
            message_id = text(body.get('messageId'), 500)
            quote = text(body.get('quote'), 20000)
            project_id = body.get('projectId')
            if project_id is not None:
                project_id = text(project_id, 200)
        except (ValueError, TypeError, AttributeError, json.JSONDecodeError):
            return self._send(400, {'ok': False, 'error': 'invalid citation payload'})

        key = hashlib.sha256(json.dumps([agent, environment_id, thread_id, message_id, body.get('quoteStart'),
                                         body.get('quoteEnd'), request]).encode()).hexdigest()
        with _lock:
            cutoff = time.time() - DEDUPE_SECONDS
            for k in [k for k, t in _seen.items() if t < cutoff]:
                del _seen[k]
            if key in _seen:
                return self._send(200, {'ok': True, 'duplicate': True})
            _seen[key] = time.time()

        if agent != 'bot':
            return self._hand_off(agent, key, body, environment_id, project_id, thread_id, message_id,
                                  quote, request)

        payload = {
            'source': 't3code', 'kind': 'cite', 'host': socket.gethostname(),
            'environmentId': environment_id, 'projectId': project_id, 'projectTitle': None,
            'threadId': thread_id, 'threadTitle': None, 'messageId': message_id,
            'quote': quote, 'request': request, 'due': None, 'note': None, 'sentAt': now(),
        }
        try:
            status = forward(payload)
        except ValueError as error:
            with _lock:
                _seen.pop(key, None)
            log('config_error')
            return self._send(500, {'ok': False, 'error': str(error)})
        except (urllib.error.URLError, OSError) as error:
            # A timeout can follow acceptance: keep the dedupe key, never auto-resend.
            log('send_uncertain', thread=thread_id, error=type(error).__name__)
            return self._send(502, {'ok': False, 'error': 'webhook connection error (may have been received; not resent)'})
        log('sent', thread=thread_id, status=status, request_chars=len(request), quote_chars=len(quote))
        if 200 <= status < 300:
            return self._send(200, {'ok': True})
        with _lock:
            _seen.pop(key, None)
        return self._send(502, {'ok': False, 'error': 'webhook returned HTTP %d' % status})

    def _hand_off(self, agent, key, body, environment_id, project_id, thread_id, message_id, quote, request):
        handoff = {
            'kind': 'cite', 'messageId': key[:32], 'host': socket.gethostname(),
            'environmentId': environment_id, 'projectId': project_id or '', 'threadId': thread_id,
            'citedMessageId': message_id, 'quote': quote, 'request': request, 'sentAt': now(),
        }
        try:
            outcome, error = hand_off(agent, handoff)
        except (OSError, subprocess.TimeoutExpired) as exc:
            outcome, error = 'failed', 'could not reach %s (%s)' % (INBOX_HOST, type(exc).__name__)
        log(outcome, agent=agent, thread=thread_id, request_chars=len(request), quote_chars=len(quote))
        if outcome == 'sent':
            return self._send(200, {'ok': True})
        # agent-inbox dedupes by messageId, so dropping the key here makes a retry safe.
        with _lock:
            _seen.pop(key, None)
        return self._send(400 if outcome == 'refused' else 502, {'ok': False, 'error': error})


if __name__ == '__main__':
    ThreadingHTTPServer.allow_reuse_address = True
    server = ThreadingHTTPServer((HOST, PORT), Handler)
    log('started', port=PORT)
    server.serve_forever()
