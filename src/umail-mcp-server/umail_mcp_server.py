#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""U-Mail MCP Server - centralized multi-user HTTP version.

Each colleague connects to the same service and puts credentials in MCP headers:
  X-Umail-User: own mailbox account
  X-Umail-Pass: own plaintext password (used in memory only to get token, never stored)
Start: python umail_mcp_server.py --port 8892 --host 0.0.0.0

Configuration priority: --config file > env vars > built-in defaults.
  --config PATH       path to a JSON config file, e.g. {"mailServer": "...",
                     "domain": "...", "aesKey": "...", "mcpPort": 8892}
  UMAIL_API_BASE      U-Mail API base url
  UMAIL_AES_KEY       password encryption key
  UMAIL_DOMAIN        mailbox domain
Deps: pip install -r requirements.txt
"""
import os, sys, time, json, contextvars, base64

from typing import Any, Dict, List, Optional
import requests
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
from mcp.server.fastmcp import FastMCP

DEFAULT_CONFIG = {
    "mailServer": "http://192.168.1.221",
    "domain": "szfixedstar.com",
    "aesKey": "6D9A39C1018F6783E545B0D1A9EB2E98",  # 默认与 U-Mail webvue settings.AES_SECRET_KEY 一致
    "mcpPort": 8892,
}


def _load_config() -> dict:
    """合并配置：内置默认值 < 环境变量 < --config 文件。"""
    cfg = dict(DEFAULT_CONFIG)
    env_map = {
        "UMAIL_API_BASE": "mailServer",
        "UMAIL_AES_KEY": "aesKey",
        "UMAIL_DOMAIN": "domain",
    }
    for env_key, field in env_map.items():
        val = os.getenv(env_key)
        if val:
            cfg[field] = val
    if "--config" in sys.argv:
        try:
            path = sys.argv[sys.argv.index("--config") + 1]
            with open(path, "r", encoding="utf-8") as fh:
                data = json.load(fh)
            for key in DEFAULT_CONFIG:
                if data.get(key) not in (None, ""):
                    cfg[key] = data[key]
        except Exception as exc:  # 配置读取失败不应让服务直接起不来
            print("WARN: failed to read config: %s" % exc, file=sys.stderr)
    return cfg


_CONFIG = _load_config()
BASE = str(_CONFIG["mailServer"]).rstrip("/")
AES_KEY_HEX = str(_CONFIG["aesKey"])
DEFAULT_DOMAIN = str(_CONFIG["domain"])


# 必须显式传 host。FastMCP 默认 host="127.0.0.1"，会自动启用 DNS rebinding 保护，
# 把 Host 白名单锁死成 127.0.0.1/localhost，于是任何用内网 IP 或域名访问的客户端
# 都会在握手第一步收到 421 Invalid Host header（豆包、WorkBuddy 等都连不上）。
mcp = FastMCP("u-mail", host="0.0.0.0", port=8892)
_REQ_CRED: contextvars.ContextVar = contextvars.ContextVar("umail_cred", default=None)
_TOKEN_CACHE: Dict[str, Dict[str, Any]] = {}


def _current_cred() -> tuple:
    cred = _REQ_CRED.get()
    if cred and cred.get("user") and cred.get("pass"):
        return cred["user"], cred["pass"]
    # 有状态会话下消息在长驻 task 里消费，中间件里 set 的 contextvar 传不过来，
    # 必须从本次请求的 Request 对象上直接取。
    user, pwd = _extract_cred(_current_request())
    if user and pwd:
        return user, pwd
    return "", ""


def _current_request():
    """取当前 MCP 请求对应的 starlette Request。"""
    try:
        ctx = mcp.get_context()
        rctx = getattr(ctx, "request_context", None)
        if rctx is None:
            return None
        return getattr(rctx, "request", None)
    except Exception:
        return None


def _extract_cred(req) -> tuple:
    """从请求里提取员工凭据。

    通道优先级：X-Umail-* 头 → Authorization: Basic → URL 查询参数。
    查询参数通道给豆包这类不支持自定义请求头的客户端用。
    """
    if req is None:
        return "", ""
    try:
        user = (req.headers.get("x-umail-user", "")
                or req.headers.get("x-u-mail-user", ""))
        pwd = (req.headers.get("x-umail-pass", "")
               or req.headers.get("x-u-mail-pass", ""))
        if not (user and pwd):
            bu, bp = _cred_from_basic(req)
            user = user or bu
            pwd = pwd or bp
        if not (user and pwd):
            q = req.query_params
            user = user or q.get("user", "") or q.get("email", "")
            pwd = pwd or q.get("pass", "") or q.get("password", "")
        return user, pwd
    except Exception:
        return "", ""


def _cred_from_basic(req) -> tuple:
    """从 Authorization: Basic base64(user:pass) 头里取凭据。"""
    try:
        auth = req.headers.get("authorization", "")
    except Exception:
        return "", ""
    if not auth.lower().startswith("basic "):
        return "", ""
    try:
        raw = base64.b64decode(auth[6:].strip()).decode("utf-8", "replace")
    except Exception:
        return "", ""
    if ":" not in raw:
        return "", ""
    u, p = raw.split(":", 1)
    return u, p


def _aes_encrypt(text: str) -> str:
    key = bytes.fromhex(AES_KEY_HEX)
    raw = text.encode("utf-8")
    pad = 16 - len(raw) % 16
    data = raw + bytes([pad]) * pad
    enc = Cipher(algorithms.AES(key), modes.ECB()).encryptor()
    return (enc.update(data) + enc.finalize()).hex().upper()


def _token() -> str:
    user, password = _current_cred()
    if not user or not password:
        raise RuntimeError("Missing credentials. Provide them via X-Umail-User / X-Umail-Pass "
                           "headers, ?user=&pass= query, or http://user:pass@host/mcp.")
    now = time.time()
    cached = _TOKEN_CACHE.get(user)
    if cached and now < cached["expire"]:
        return cached["value"]
    r = requests.post(BASE + "/api/v1/login/",
        json={"username": user, "password": _aes_encrypt(password)},
        headers={"Content-Type": "application/json"}, timeout=25)
    if r.status_code != 200:
        raise RuntimeError("Login failed(%s) HTTP %s: %s" % (user, r.status_code, r.text[:400]))
    tok = (r.json() or {}).get("token")
    if not tok:
        raise RuntimeError("No token(%s): %s" % (user, r.text[:200]))
    _TOKEN_CACHE[user] = {"value": tok, "expire": now + 7000}
    return tok


def _request(method: str, path: str, *, params=None, json_body=None,
             form: Optional[List[tuple]] = None, files=None, expect=(200, 201)) -> Any:
    headers = {"Accept": "application/json", "Authorization": "JWT " + _token()}
    if json_body is not None:
        headers["Content-Type"] = "application/json"
    r = requests.request(method, BASE + path, headers=headers, params=params,
        json=json_body, data=form, files=files, timeout=60)
    if r.status_code not in expect:
        raise RuntimeError("API HTTP %s %s %s: %s" % (r.status_code, method, path, r.text[:600]))
    if not r.content:
        return {"ok": True, "http_status": r.status_code}
    try:
        return r.json()
    except Exception:
        return {"ok": True, "http_status": r.status_code, "text": r.text[:2000]}


def _clean(**kw) -> Dict[str, Any]:
    return {k: v for k, v in kw.items() if v is not None and v != ""}


@mcp.tool()
def umail_whoami() -> str:
    """Show which mailbox account the current connection uses."""
    user, _ = _current_cred()
    return "Identity: %s | Mode: centralized HTTP" % (user or "not configured")


@mcp.tool()
def umail_health() -> str:
    """Check U-Mail API reachability and current account usability."""
    user, _ = _current_cred()
    try:
        probe = requests.post(BASE + "/api/v1/login/", json={}, timeout=15)
        base_ok = probe.status_code in (400, 200)
    except Exception as exc:
        return "API unreachable: %s (%s)" % (BASE, exc)
    try:
        _token(); tok_ok, detail = True, "token OK"
    except Exception as exc:
        tok_ok, detail = False, str(exc)[:300]
    return "API=%s reachable=%s | account=%s | token=%s | %s" % (
        BASE, "yes" if base_ok else "no", user or "not configured", "OK" if tok_ok else "FAIL", detail)


@mcp.tool()
def umail_list_folders(username: str = "") -> Any:
    """List mailbox folders. Empty username means current account."""
    return _request("GET", "/api/v1/folder/", params=_clean(username=username))


@mcp.tool()
def umail_list_messages(username: str = "", folder: str = "INBOX", search: str = "ALL",
    sender: str = "", subject: str = "", content: str = "", page: int = 1,
    page_size: int = 20, sort: str = "REVERSE ARRIVAL") -> Any:
    """Search/list messages. search: ALL/seen/unseen/flagged."""
    p = _clean(username=username, raw_name=folder, search=search, sender=sender,
        subject=subject, content=content, page=page, page_size=page_size, sort=sort)
    return _request("GET", "/api/v1/message/", params=p)


@mcp.tool()
def umail_get_message(username: str, uid: int, folder: str = "INBOX") -> Any:
    """Read one message by uid."""
    return _request("GET", "/api/v1/message/%s/" % uid, params=_clean(username=username, raw_name=folder))


@mcp.tool()
def umail_send_mail(to: List[str], subject: str, username: str = "", plain_text: str = "",
    html_text: str = "", cc: Optional[List[str]] = None, bcc: Optional[List[str]] = None,
    reply_to: str = "", action: str = "sent", is_save_sent: bool = True,
    is_priority: bool = False, is_confirm_read: bool = False,
    attachment_paths: Optional[List[str]] = None) -> Any:
    """Send mail as current account. Need plain_text or html_text. action=draft saves draft."""
    if not plain_text and not html_text and action == "sent":
        raise ValueError("plain_text or html_text is required")
    form = [("username", username or ""), ("action", action), ("subject", subject),
        ("is_save_sent", "true" if is_save_sent else "false"),
        ("is_priority", "true" if is_priority else "false"),
        ("is_confirm_read", "true" if is_confirm_read else "false")]
    if plain_text: form.append(("plain_text", plain_text))
    if html_text: form.append(("html_text", html_text))
    if reply_to: form.append(("reply_to", reply_to))
    for x in (to or []): form.append(("to", x))
    for x in (cc or []): form.append(("cc", x))
    for x in (bcc or []): form.append(("bcc", x))
    handles, files = [], None
    if attachment_paths:
        files = []
        for path in attachment_paths:
            fp = open(path, "rb"); handles.append(fp)
            files.append(("files", (os.path.basename(path), fp)))
    try:
        return _request("POST", "/api/v1/message/sent/", form=form, files=files, expect=(200, 201))
    finally:
        for fp in handles: fp.close()


@mcp.tool()
def umail_mark_messages(username: str, uids: List[int], flag: str, folder: str = "INBOX") -> Any:
    """Set flags: read / unread / flagged / unflagged."""
    if flag not in ("read", "unread", "flagged", "unflagged"):
        raise ValueError("flag must be read/unread/flagged/unflagged")
    form = [("username", username), ("raw_name", folder), ("flag", flag)] + [("uids", str(u)) for u in uids]
    return _request("POST", "/api/v1/message/flag/", form=form)


@mcp.tool()
def umail_delete_messages(username: str, uids: List[int], folder: str = "INBOX",
    confirm: bool = False, permanent: bool = False) -> Any:
    """Move to trash; permanent=True deletes forever. Needs confirm=True."""
    if not confirm: raise ValueError("Dangerous: set confirm=True to delete")
    path = "/api/v1/message/prune/" if permanent else "/api/v1/message/delete/"
    form = [("username", username), ("raw_name", folder)] + [("uids", str(u)) for u in uids]
    return _request("POST", path, form=form)


@mcp.tool()
def umail_list_mailboxes(domain: str = "", keyword: str = "", page: int = 1, page_size: int = 50) -> Any:
    """List mail accounts (admin only)."""
    return _request("GET", "/api/v1/mailbox/", params=_clean(domain=domain or DEFAULT_DOMAIN,
        keyword=keyword, page=page, page_size=page_size))


@mcp.tool()
def umail_get_mailbox_by_number(eenumber: str) -> Any:
    """Get one account by employee number (admin only)."""
    return _request("GET", "/api/v1/mailbox/query/", params={"eenumber": eenumber})


@mcp.tool()
def umail_create_mailbox(username: str, password: str, realname: str, mbsize: int = 100,
    ndsize: int = 100, eenumber: str = "", tel_mobile: str = "", disabled: str = "-1") -> Any:
    """Create account (admin only). Plain password encrypted automatically."""
    form = list(_clean(username=username, password=_aes_encrypt(password), realname=realname,
        mbsize=mbsize, ndsize=ndsize, eenumber=eenumber, tel_mobile=tel_mobile, disabled=disabled).items())
    return _request("POST", "/api/v1/mailbox/", form=form, expect=(200, 201))


@mcp.tool()
def umail_update_mailbox(username: str, realname: str = "", password: str = "", mbsize: int = 0,
    ndsize: int = 0, disabled: str = "", eenumber: str = "", tel_mobile: str = "") -> Any:
    """Update account (admin only). Only pass fields to change."""
    fields = {"username": username}
    if realname: fields["realname"] = realname
    if password: fields["password"] = _aes_encrypt(password)
    if mbsize: fields["mbsize"] = mbsize
    if ndsize: fields["ndsize"] = ndsize
    if disabled: fields["disabled"] = disabled
    if eenumber: fields["eenumber"] = eenumber
    if tel_mobile: fields["tel_mobile"] = tel_mobile
    return _request("POST", "/api/v1/mailbox/update/", form=list(fields.items()))


@mcp.tool()
def umail_delete_mailbox(username: str, confirm: bool = False) -> Any:
    """Delete account (admin only, dangerous). Needs confirm=True."""
    if not confirm: raise ValueError("Dangerous: set confirm=True to delete account")
    return _request("POST", "/api/v1/mailbox/delete/", form=[("username", username)], expect=(200, 204))


@mcp.tool()
def umail_list_domains() -> Any:
    """List all mail domains (admin only)."""
    return _request("GET", "/api/v1/domain/")


@mcp.tool()
def umail_list_departments(domain: str = "") -> Any:
    """List departments (admin only)."""
    return _request("GET", "/api/v1/department/", params=_clean(domain=domain or DEFAULT_DOMAIN))


@mcp.tool()
def umail_list_mailing_lists() -> Any:
    """List external mailing lists (admin only)."""
    return _request("GET", "/api/v1/extlist/")


@mcp.tool()
def umail_list_aliases(domain: str = "", page: int = 1, page_size: int = 30) -> Any:
    """List mail aliases (admin only)."""
    return _request("GET", "/api/v1/alias/", params=_clean(domain=domain or DEFAULT_DOMAIN,
        page=page, page_size=page_size))


def _build_http_app():
    from starlette.middleware.base import BaseHTTPMiddleware
    class CredentialMiddleware(BaseHTTPMiddleware):
        async def dispatch(self, request, call_next):
            # 凭据来源按优先级：HTTP 头 → URL 查询参数 → URL userinfo
            user, pwd = _extract_cred(request)
            token = _REQ_CRED.set({"user": user, "pass": pwd})
            try:
                return await call_next(request)
            finally:
                _REQ_CRED.reset(token)
    app = mcp.streamable_http_app()
    app.add_middleware(CredentialMiddleware)
    return app


if __name__ == "__main__":
    port, host = 8892, "0.0.0.0"
    if "--port" in sys.argv:
        try: port = int(sys.argv[sys.argv.index("--port") + 1])
        except (ValueError, IndexError): pass
    if "--host" in sys.argv:
        host = sys.argv[sys.argv.index("--host") + 1]
    # 显式 --port 优先于配置文件里的端口
    if "--port" not in sys.argv:
        port = int(_CONFIG.get("mcpPort") or port)
    # 同步真实端口到 MCP 设置
    try:
        mcp.settings.port = port
    except Exception:
        pass
    if not AES_KEY_HEX:
        print("WARN: aesKey is empty. Set it in the config file or UMAIL_AES_KEY env var.", file=sys.stderr)
    print("U-Mail MCP service starting: http://%s:%s/mcp" % (host, port), file=sys.stderr)
    import uvicorn
    uvicorn.run(_build_http_app(), host=host, port=port, log_level="warning")
