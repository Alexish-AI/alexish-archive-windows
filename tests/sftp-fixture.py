"""Loopback SFTP test server. Requires Paramiko in the test environment."""

import base64
import errno
import hashlib
import json
import os
from pathlib import Path
import socket
import sys
import threading

import paramiko


class TestServer(paramiko.ServerInterface):
    def check_auth_password(self, username, password):
        return (paramiko.AUTH_SUCCESSFUL if username == 'fixture' and password == self.password
                else paramiko.AUTH_FAILED)

    def check_channel_request(self, kind, chanid):
        return (paramiko.OPEN_SUCCEEDED if kind == 'session'
                else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED)


def status(method):
    def run(*args):
        try:
            value = method(*args)
            return paramiko.SFTP_OK if value is None else value
        except OSError as error:
            return paramiko.SFTPServer.convert_errno(error.errno)
    return run


class LocalFiles(paramiko.SFTPServerInterface):
    def __init__(self, server, *, root):
        super().__init__(server)
        self.root = root

    def local(self, path):
        target = (self.root / path.lstrip('/')).resolve()
        if not target.is_relative_to(self.root):
            raise PermissionError(errno.EACCES, 'fixture root boundary')
        return target

    @status
    def list_folder(self, path):
        entries = []
        for item in self.local(path).iterdir():
            attrs = paramiko.SFTPAttributes.from_stat(item.lstat(), filename=item.name)
            entries.append(attrs)
        return entries

    @status
    def stat(self, path):
        return paramiko.SFTPAttributes.from_stat(self.local(path).stat())

    lstat = stat

    @status
    def open(self, path, flags, attr):
        descriptor = os.open(self.local(path), flags | os.O_BINARY)
        mode = 'r+b' if flags & os.O_RDWR else 'wb' if flags & os.O_WRONLY else 'rb'
        stream = os.fdopen(descriptor, mode, buffering=0)
        handle = paramiko.SFTPHandle(flags)
        handle.readfile = stream
        handle.writefile = stream
        return handle

    @status
    def mkdir(self, path, attr):
        self.local(path).mkdir()

    @status
    def rmdir(self, path):
        self.local(path).rmdir()

    @status
    def remove(self, path):
        self.local(path).unlink()

    @status
    def rename(self, old, new):
        os.rename(self.local(old), self.local(new))


def main(root, address):
    root = Path(root).resolve(strict=True)
    (root / 'copies').mkdir()
    key = paramiko.RSAKey.generate(2048)
    pin = 'SHA256:' + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip('=')
    password = os.environ.pop('ALEXISH_FIXTURE_SFTP_PASSWORD')

    def session(connection):
        with paramiko.Transport(connection) as transport:
            transport.add_server_key(key)
            transport.set_subsystem_handler('sftp', paramiko.SFTPServer, LocalFiles, root=root)
            credentials = TestServer()
            credentials.password = password
            try:
                transport.start_server(server=credentials)
                while transport.is_active():
                    threading.Event().wait(0.1)
            except (OSError, EOFError, paramiko.SSHException):
                pass

    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        listener.listen()
        Path(address).write_text(json.dumps({'port': listener.getsockname()[1], 'fingerprint': pin}), encoding='utf-8')
        while True:
            connection, _ = listener.accept()
            threading.Thread(target=session, args=(connection,), daemon=True).start()


if __name__ == '__main__':
    main(*sys.argv[1:])
