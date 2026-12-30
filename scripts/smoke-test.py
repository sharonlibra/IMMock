#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""IMMock 冒烟测试：覆盖 AskForm 实际调用的钉钉 / 飞书 / 企微接口。

用法:
    python scripts/smoke-test.py [base_url]
默认 base_url = http://127.0.0.1:5080
"""

import json
import sys
import time
import urllib.parse
import urllib.request
import uuid

BASE = (sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5080").rstrip("/")
PASSED = 0


def call(method, path, body=None, headers=None, form=False, raw_body=None):
    url = path if path.startswith("http") else BASE + path
    hdrs = dict(headers or {})

    if raw_body is not None:
        data = raw_body
    elif body is None:
        data = None
    elif form:
        data = urllib.parse.urlencode(body, encoding="utf-8").encode("utf-8")
        hdrs.setdefault("Content-Type", "application/x-www-form-urlencoded; charset=utf-8")
    else:
        data = json.dumps(body, ensure_ascii=False).encode("utf-8")
        hdrs.setdefault("Content-Type", "application/json; charset=utf-8")

    request = urllib.request.Request(url, data=data, headers=hdrs, method=method)
    try:
        with urllib.request.urlopen(request, timeout=15) as response:
            text = response.read().decode("utf-8", errors="replace")
            status = response.status
    except urllib.error.HTTPError as error:
        text = error.read().decode("utf-8", errors="replace")
        status = error.code

    try:
        return status, json.loads(text)
    except json.JSONDecodeError:
        return status, text


def check(name, condition, detail=""):
    global PASSED
    if not condition:
        print("FAIL  " + name + ("  -> " + str(detail) if detail else ""))
        raise SystemExit(1)
    PASSED += 1
    print("ok    " + name)


def multipart_upload(path, field_name, file_name, content, content_type, headers=None):
    boundary = "----immock" + uuid.uuid4().hex
    lines = []
    lines.append(("--" + boundary + "\r\n").encode())
    lines.append(('Content-Disposition: form-data; name="%s"; filename="%s"\r\n' % (field_name, file_name)).encode())
    lines.append(("Content-Type: " + content_type + "\r\n\r\n").encode())
    lines.append(content)
    lines.append(("\r\n--" + boundary + "--\r\n").encode())
    raw = b"".join(lines)
    hdrs = dict(headers or {})
    hdrs["Content-Type"] = "multipart/form-data; boundary=" + boundary
    return call("POST", path, headers=hdrs, raw_body=raw)


def main():
    # 清空旧数据，并把 Token 配置恢复成官方默认值，保证断言稳定
    call("POST", "/api/messages/clear")
    call("POST", "/api/tokens/expire", body={})
    _, settings = call("GET", "/api/settings")
    settings["failureRate"] = 0
    settings["minLatencyMs"] = 0
    settings["maxLatencyMs"] = 0
    for platform in ("feishu", "dingtalk", "wecom"):
        settings["platforms"][platform]["tokenTtlSeconds"] = 7200
        settings["platforms"][platform]["strictTokenValidation"] = True
    call("PUT", "/api/settings", settings)

    print("\n=== 飞书 ===")
    status, token_body = call("POST", "/open-apis/auth/v3/tenant_access_token/internal",
                              {"app_id": "cli_mock", "app_secret": "secret"})
    check("tenant_access_token", token_body.get("code") == 0 and token_body.get("expire") == 7200, token_body)
    feishu_token = token_body["tenant_access_token"]

    # AskForm 实际使用带尾斜杠的地址 + 表单提交
    status, slash_body = call("POST", "/open-apis/auth/v3/tenant_access_token/internal/",
                              {"app_id": "cli_form", "app_secret": "secret"}, form=True)
    check("飞书 token(表单+尾斜杠)", slash_body.get("code") == 0 and slash_body.get("tenant_access_token"), slash_body)
    auth = {"Authorization": "Bearer " + feishu_token}

    status, sent = call("POST", "/open-apis/im/v1/messages?receive_id_type=user_id",
                        {"receive_id": "ou_123", "msg_type": "text",
                         "content": json.dumps({"text": "你好，这是一条 **飞书** 文本消息"}, ensure_ascii=False)},
                        headers=auth)
    check("飞书发送文本", sent.get("code") == 0 and sent.get("data", {}).get("message_id"), sent)

    # 带平台前缀的路径（与不带前缀的官方路径同时可用）
    status, prefixed_token = call("POST", "/feishu/open-apis/auth/v3/tenant_access_token/internal/",
                                  {"app_id": "cli_prefix", "app_secret": "secret"}, form=True)
    check("飞书前缀 token", prefixed_token.get("code") == 0 and prefixed_token.get("tenant_access_token"), prefixed_token)
    status, prefixed_sent = call("POST", "/feishu/open-apis/im/v1/messages?receive_id_type=user_id",
                                 {"receive_id": "ou_prefix", "msg_type": "text",
                                  "content": json.dumps({"text": "通过 /feishu 前缀发送"}, ensure_ascii=False)},
                                 headers={"Authorization": "Bearer " + prefixed_token["tenant_access_token"]})
    check("飞书前缀发送", prefixed_sent.get("code") == 0, prefixed_sent)

    post_content = json.dumps({"zh_cn": {"title": "问卷提醒", "content": [[{"tag": "md", "text": "请于 **今天 18:00** 前完成问卷。"}]]}}, ensure_ascii=False)
    status, sent = call("POST", "/open-apis/im/v1/messages?receive_id_type=email",
                        {"receive_id": "a@b.com", "msg_type": "post", "content": post_content}, headers=auth)
    check("飞书发送富文本", sent.get("code") == 0, sent)

    card = {
        "schema": "2.0",
        "config": {"update_multi": True},
        "header": {"title": {"tag": "plain_text", "content": "待办提醒"}, "template": "blue"},
        "body": {"elements": [
            {"tag": "markdown", "content": "你有 **1** 份问卷待填写。"},
            {"tag": "button", "text": {"tag": "plain_text", "content": "立即填写"}, "type": "primary",
             "behaviors": [{"type": "open_url", "default_url": "https://example.com/form"}]}
        ]}
    }
    status, sent = call("POST", "/open-apis/im/v1/messages?receive_id_type=user_id",
                        {"receive_id": "ou_123", "msg_type": "interactive",
                         "content": json.dumps(card, ensure_ascii=False)}, headers=auth)
    check("飞书发送卡片", sent.get("code") == 0 and sent.get("data", {}).get("message_id"), sent)
    card_message_id = sent["data"]["message_id"]

    status, task = call("POST", "/open-apis/task/v1/tasks?user_id_type=user_id",
                        {"rich_summary": "填写满意度问卷", "rich_description": "请在下班前完成",
                         "follower_ids": ["ou_123"],
                         "due": {"time": 1893456000, "timezone": "Asia/Shanghai", "is_all_day": False}},
                        headers=auth)
    check("飞书创建任务", task.get("code") == 0 and task.get("data", {}).get("task", {}).get("id"), task)
    task_id = task["data"]["task"]["id"]

    status, patched = call("PATCH", "/open-apis/task/v1/tasks/%s?user_id_type=user_id" % task_id,
                           {"task": {"rich_summary": "更新后的任务", "rich_description": "更新描述"},
                            "update_fields": ["rich_summary"]}, headers=auth)
    check("飞书更新任务", patched.get("code") == 0, patched)

    status, completed = call("POST", "/open-apis/task/v1/tasks/%s/complete" % task_id, {}, headers=auth)
    check("飞书完成任务", completed.get("code") == 0, completed)

    status, recalled = call("DELETE", "/open-apis/im/v1/messages/" + card_message_id, headers=auth)
    check("飞书撤回消息", recalled.get("code") == 0, recalled)

    print("\n=== 钉钉 ===")
    status, token_body = call("POST", "/v1.0/oauth2/accessToken",
                              {"appKey": "ding_mock", "appSecret": "secret"})
    check("钉钉 accessToken", token_body.get("accessToken") and token_body.get("expireIn") == 7200, token_body)
    ding_token = token_body["accessToken"]
    openapi_headers = {"x-acs-dingtalk-access-token": ding_token}

    msg = {"msgtype": "markdown", "markdown": {"title": "问卷待办", "text": "### 你有新的问卷\n请于 **今天 18:00** 前完成。"}}
    status, submitted = call("POST", "/topapi/message/corpconversation/asyncsend_v2",
                             {"access_token": ding_token, "agent_id": "123456",
                              "userid_list": "u_001,u_002", "msg": json.dumps(msg, ensure_ascii=False)}, form=True)
    check("钉钉工作通知(markdown)", submitted.get("errcode") == 0 and isinstance(submitted.get("task_id"), int), submitted)
    task_id_number = submitted["task_id"]

    status, prefixed_ding = call("POST", "/dingtalk/v1.0/oauth2/accessToken",
                                 {"appKey": "ding_prefix", "appSecret": "secret"})
    check("钉钉前缀 token", prefixed_ding.get("accessToken"), prefixed_ding)
    status, prefixed_notify = call("POST", "/dingtalk/topapi/message/corpconversation/asyncsend_v2",
                                   {"access_token": prefixed_ding["accessToken"], "agent_id": "1",
                                    "userid_list": "u_prefix", "msg": json.dumps(msg, ensure_ascii=False)}, form=True)
    check("钉钉前缀发送", prefixed_notify.get("errcode") == 0, prefixed_notify)

    status, result = call("POST", "/topapi/message/corpconversation/getsendresult",
                          {"access_token": ding_token, "agent_id": "123456", "task_id": task_id_number}, form=True)
    check("钉钉发送结果", result.get("errcode") == 0 and result.get("send_result") is not None, result)

    status, userinfo = call("POST", "/topapi/v2/user/getuserinfo?access_token=" + urllib.parse.quote(ding_token),
                            {"code": "testcase01"}, form=True)
    check("钉钉免登码换 userid(form)", userinfo.get("errcode") == 0 and userinfo.get("result", {}).get("userid") == "testcase01", userinfo)

    status, userinfo_json = call("POST", "/topapi/v2/user/getuserinfo",
                                 {"access_token": ding_token, "code": "testcase02"})
    check("钉钉免登码换 userid(json)", userinfo_json.get("errcode") == 0 and userinfo_json.get("result", {}).get("userid") == "testcase02", userinfo_json)

    status, userinfo_prefixed = call("POST", "/dingtalk/topapi/v2/user/getuserinfo?access_token=" + urllib.parse.quote(ding_token),
                                     {"code": "testcase03"}, form=True)
    check("钉钉免登码换 userid(前缀)", userinfo_prefixed.get("errcode") == 0 and userinfo_prefixed.get("result", {}).get("userid") == "testcase03", userinfo_prefixed)

    status, userinfo_no_code = call("POST", "/topapi/v2/user/getuserinfo?access_token=" + urllib.parse.quote(ding_token),
                                    {}, form=True)
    check("钉钉免登码缺少 code 报错", userinfo_no_code.get("errcode") == 400, userinfo_no_code)

    status, by_mobile = call("POST", "/topapi/v2/user/getbymobile",
                             {"access_token": ding_token, "mobile": "13800000000"}, form=True)
    check("钉钉按手机号查用户(form)", by_mobile.get("errcode") == 0 and by_mobile.get("result", {}).get("userid"), by_mobile)

    status, by_mobile_json = call("POST", "/topapi/v2/user/getbymobile?access_token=" + urllib.parse.quote(ding_token),
                                  {"mobile": "13800000000", "support_exclusive_account_search": True})
    check("钉钉按手机号查用户(json)", by_mobile_json.get("errcode") == 0 and by_mobile_json.get("result", {}).get("userid"), by_mobile_json)

    user_id = by_mobile["result"]["userid"]
    status, user = call("POST", "/topapi/v2/user/get",
                        {"access_token": ding_token, "userid": user_id}, form=True)
    check("钉钉用户详情", user.get("errcode") == 0 and user.get("result", {}).get("unionid"), user)
    union_id = user["result"]["unionid"]

    status, todo = call("POST", "/v1.0/todo/users/%s/tasks" % user_id,
                        {"sourceId": "entry_1", "subject": "填写问卷", "description": "请及时完成",
                         "creatorId": union_id, "executorIds": [user_id], "participantIds": [user_id],
                         "dueTime": 1893456000000,
                         "detailUrl": {"appUrl": "https://example.com/app", "pcUrl": "https://example.com/pc"}},
                        headers=openapi_headers)
    check("钉钉创建待办", todo.get("id"), todo)
    todo_id = todo["id"]

    status, todo_update = call("PUT", "/v1.0/todo/users/%s/tasks/%s" % (user_id, todo_id),
                               {"subject": "填写问卷(已更新)", "description": "更新描述", "done": True},
                               headers=openapi_headers)
    check("钉钉更新待办", todo_update.get("id") == todo_id, todo_update)

    status, todo_delete = call("DELETE", "/v1.0/todo/users/%s/tasks/%s" % (user_id, todo_id),
                               {"operatorId": union_id}, headers=openapi_headers)
    check("钉钉删除待办", status == 200, todo_delete)

    png = bytes.fromhex(
        "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c489"
        "0000000b49444154789c6360000000020001e221bc330000000049454e44ae426082")
    status, media = multipart_upload("/media/upload?type=image&access_token=" + urllib.parse.quote(ding_token),
                                     "media", "pixel.png", png, "image/png")
    check("钉钉上传图片", media.get("errcode") == 0 and media.get("media_id"), media)
    media_id = media["media_id"]

    image_msg = {"msgtype": "image", "image": {"media_id": media_id}}
    status, image_sent = call("POST", "/topapi/message/corpconversation/asyncsend_v2",
                              {"access_token": ding_token, "agent_id": "123456", "userid_list": user_id,
                               "msg": json.dumps(image_msg)}, form=True)
    check("钉钉工作通知(image)", image_sent.get("errcode") == 0, image_sent)

    status, media_get = call("GET", "/api/media/" + media_id)
    check("媒体文件可访问", status == 200, status)

    print("\n=== 企业微信 ===")
    status, token_body = call("GET", "/cgi-bin/gettoken?corpid=ww_mock&corpsecret=secret")
    check("企微 gettoken", token_body.get("errcode") == 0 and token_body.get("expires_in") == 7200, token_body)
    wecom_token = token_body["access_token"]

    status, post_token = call("POST", "/cgi-bin/gettoken",
                              {"corpid": "ww_mock", "corpsecret": "secret"}, form=True)
    check("企微 gettoken(表单 POST)", post_token.get("errcode") == 0 and post_token.get("access_token"), post_token)

    textcard = {"touser": "u_001|u_002", "msgtype": "textcard", "agentid": 100001,
                "textcard": {"title": "问卷提醒", "description": "请于 <div class=\"highlight\">今天 18:00</div> 前完成。",
                             "url": "https://example.com/form", "btntxt": "查看详情"}}
    status, sent = call("POST", "/cgi-bin/message/send?access_token=" + urllib.parse.quote(wecom_token), textcard)
    check("企微发送文本卡片", sent.get("errcode") == 0, sent)

    markdown = {"touser": "u_001", "msgtype": "markdown", "agentid": 100001,
                "markdown": {"content": "**问卷提醒**\n> 请于今天 18:00 前完成。"}}
    status, sent = call("POST", "/cgi-bin/message/send?access_token=" + urllib.parse.quote(wecom_token), markdown)
    check("企微发送 markdown", sent.get("errcode") == 0, sent)

    text = {"touser": "u_001", "msgtype": "text", "agentid": 100001, "text": {"content": "你好，企业微信"}}
    status, sent = call("POST", "/cgi-bin/message/send?access_token=" + urllib.parse.quote(wecom_token), text)
    check("企微发送文本", sent.get("errcode") == 0, sent)

    status, prefixed_wc = call("GET", "/wecom/cgi-bin/gettoken?corpid=ww_prefix&corpsecret=secret")
    check("企微前缀 token", prefixed_wc.get("errcode") == 0 and prefixed_wc.get("access_token"), prefixed_wc)
    status, prefixed_sent = call("POST", "/wecom/cgi-bin/message/send?access_token=" + urllib.parse.quote(prefixed_wc["access_token"]), text)
    check("企微前缀发送", prefixed_sent.get("errcode") == 0, prefixed_sent)

    status, userid = call("POST", "/cgi-bin/user/getuserid?access_token=" + urllib.parse.quote(wecom_token),
                          {"mobile": "13800000000"})
    check("企微手机号查 userid", userid.get("errcode") == 0 and userid.get("userid"), userid)

    status, userid_email = call("POST", "/cgi-bin/user/get_userid_by_email?access_token=" + urllib.parse.quote(wecom_token),
                                {"email": "mock.user@example.com", "email_type": 1})
    check("企微邮箱查 userid", userid_email.get("errcode") == 0 and userid_email.get("userid"), userid_email)

    status, openids = call("POST", "/cgi-bin/batch/userid_to_openuserid?access_token=" + urllib.parse.quote(wecom_token),
                           {"userid_list": ["u_001", "u_002"]})
    check("企微 userid 转 openuserid(array)", openids.get("errcode") == 0 and len(openids.get("open_userid_list", [])) == 2, openids)

    status, openids2 = call("POST", "/cgi-bin/batch/userid_to_openuserid?access_token=" + urllib.parse.quote(wecom_token),
                            {"userid_list": "u_001|u_002"})
    check("企微 userid 转 openuserid(pipe)", openids2.get("errcode") == 0 and len(openids2.get("open_userid_list", [])) == 2, openids2)

    status, users = call("GET", "/cgi-bin/user/list?access_token=" + urllib.parse.quote(wecom_token) + "&department_id=1")
    check("企微部门成员", users.get("errcode") == 0 and users.get("userlist"), users)

    print("\n=== 管理接口 / Token 过期 ===")
    status, messages = call("GET", "/api/messages?limit=500")
    check("消息已记录", messages.get("total", 0) >= 10, messages.get("total"))
    check("三个平台都有消息",
          messages.get("counts", {}).get("feishu", 0) >= 3 and
          messages.get("counts", {}).get("dingtalk", 0) >= 3 and
          messages.get("counts", {}).get("wecom", 0) >= 3,
          messages.get("counts"))

    status, settings = call("GET", "/api/settings")
    check("读取设置", settings.get("platforms", {}).get("feishu", {}).get("tokenTtlSeconds") == 7200, settings)

    status, tokens = call("GET", "/api/tokens")
    check("Token 列表", len(tokens.get("items", [])) >= 3, len(tokens.get("items", [])))

    status, expired = call("POST", "/api/tokens/expire", {})
    check("全部 Token 立即过期", status == 200 and expired.get("expired", 0) >= 3, expired)

    status, denied = call("POST", "/open-apis/im/v1/messages",
                          {"receive_id": "x", "msg_type": "text", "content": "{\"text\":\"x\"}"}, headers=auth)
    check("过期飞书 Token 被拒绝", denied.get("code") != 0, denied)

    status, denied = call("POST", "/topapi/message/corpconversation/asyncsend_v2",
                          {"access_token": ding_token, "agent_id": "1", "userid_list": "u_001",
                           "msg": json.dumps(msg, ensure_ascii=False)}, form=True)
    check("过期钉钉 Token 被拒绝", denied.get("errcode") == 40014, denied)

    status, denied = call("POST", "/cgi-bin/message/send?access_token=" + urllib.parse.quote(wecom_token), text)
    check("过期企微 Token 被拒绝", denied.get("errcode") in (40014, 42001), denied)

    # 真正按时间过期：把有效期设为 5 秒，等 6 秒后再调用
    _, settings = call("GET", "/api/settings")
    settings["platforms"]["wecom"]["tokenTtlSeconds"] = 5
    call("PUT", "/api/settings", settings)
    _, short_token = call("GET", "/cgi-bin/gettoken?corpid=ww_short&corpsecret=secret")
    check("短有效期签发", short_token.get("expires_in") == 5, short_token)
    print("      等待 6 秒验证自然过期 ...")
    time.sleep(6)
    status, denied = call("POST", "/cgi-bin/message/send?access_token=" + urllib.parse.quote(short_token["access_token"]), text)
    check("Token 到期后被拒绝", denied.get("errcode") == 42001, denied)

    settings["platforms"]["wecom"]["tokenTtlSeconds"] = 7200
    call("PUT", "/api/settings", settings)

    print("\n全部通过：%d 项" % PASSED)


if __name__ == "__main__":
    main()