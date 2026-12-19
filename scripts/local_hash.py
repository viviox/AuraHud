"""Print a local-only AuraHud verifier. This format cannot authenticate to the web app."""
from base64 import b64encode
from getpass import getpass
from hashlib import pbkdf2_hmac
from secrets import token_bytes

value = getpass("Local AuraHud passphrase: ")
if not 12 <= len(value.encode("utf-8")) <= 240 or value != value.strip() or value != getpass("Repeat: "):
    raise SystemExit("Use 12-240 UTF-8 bytes. Check whitespace and confirmation.")
salt = token_bytes(16)
digest = pbkdf2_hmac("sha256", value.encode(), salt, 600000)
print("ah-local-1$" + b64encode(salt).decode() + "$" + b64encode(digest).decode())
