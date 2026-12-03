#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""向 IMMock 注入一批演示消息，方便预览 Web 界面效果。

用法:
    python scripts/demo-data.py [base_url]
默认 base_url = http://127.0.0.1:5080
"""

import io
import json
import os
import sys
import tempfile
import time
import urllib.parse
import urllib.request
import uuid

BASE = (sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5080").rstrip("/")


def call(method, path, body=None, headers=None, form=False, raw_body=None):
    url = BASE + path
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
        with urllib.request.urlopen(request, timeout=20) as response:
            text = response.read().decode("utf-8", errors="replace")
            status = response.status
    except urllib.error.HTTPError as error:
        text = error.read().decode("utf-8", errors="replace")
        status = error.code

    try:
        return status, json.loads(text)
    except json.JSONDecodeError:
        return status, text


def multipart_upload(path, field, filename, content, content_type):
    boundary = "----immock" + uuid.uuid4().hex
    parts = [
        ("--" + boundary + "\r\n").encode(),
        ('Content-Disposition: form-data; name="%s"; filename="%s"\r\n' % (field, filename)).encode(),
        ("Content-Type: " + content_type + "\r\n\r\n").encode(),
        content,
        ("\r\n--" + boundary + "--\r\n").encode(),
    ]
    return call("POST", path, raw_body=b"".join(parts), headers={
        "Content-Type": "multipart/form-data; boundary=" + boundary
    })


def make_chart_png():
    """生成一张问卷统计图，用于钉钉图片消息预览。"""
    try:
        from PIL import Image, ImageDraw, ImageFont

        width, height = 720, 420
        image = Image.new("RGB", (width, height))
        draw = ImageDraw.Draw(image)

        # 浅色渐变背景
        for y in range(height):
            ratio = y / max(1, height - 1)
            color = (
                int(238 + (226 - 238) * ratio),
                int(244 + (235 - 244) * ratio),
                int(255 + (250 - 255) * ratio),
            )
            draw.line([(0, y), (width, y)], fill=color)

        draw.rounded_rectangle([24, 24, width - 24, height - 24], radius=24,
                               fill="white", outline="#dbe4ff", width=2)

        font_path = next((p for p in [
            r"C:\Windows\Fonts\msyh.ttc",
            r"C:\Windows\Fonts\simhei.ttf",
            "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttc",
            "/System/Library/Fonts/PingFang.ttc",
        ] if os.path.exists(p)), None)

        def font(size, bold=False):
            if font_path:
                return ImageFont.truetype(font_path, size)
            return ImageFont.load_default()

        draw.text((60, 58), "员工满意度调查", fill="#1f2937", font=font(34))
        draw.text((60, 112), "问卷回收进度", fill="#8a93a6", font=font(18))

        draw.text((60, 150), "68%", fill="#2563eb", font=font(64, bold=True))
        draw.text((250, 186), "136 / 200 人已提交", fill="#5b6475", font=font(20))

        draw.rounded_rectangle([60, 260, 660, 290], radius=15, fill="#e5edff")
        draw.rounded_rectangle([60, 260, 60 + int(600 * 0.68), 290], radius=15, fill="#3370ff")
        draw.text((60, 320), "截止时间：今天 18:00", fill="#5b6475", font=font(18))
        draw.text((60, 352), "AskForm · IMMock 演示数据", fill="#9aa1ad", font=font(15))

        buffer = io.BytesIO()
        image.save(buffer, format="PNG")
        return buffer.getvalue()
    except Exception:
        # Pillow 不可用时使用一张 1x1 PNG，保证脚本仍可运行
        return bytes.fromhex(
            "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c489"
            "0000000b49444154789c6360000000020001e221bc330000000049454e44ae426082")


def main():
    # 清空旧消息，保证每次演示数据一致
    call("POST", "/api/messages/clear")

    print("==> 注入飞书消息")
    _, body = call("POST", "/feishu/open-apis/auth/v3/tenant_access_token/internal",
                   {"app_id": "cli_demo", "app_secret": "demo"})
    feishu_token = body["tenant_access_token"]
    feishu_auth = {"Authorization": "Bearer " + feishu_token}
    feishu_send = "/feishu/open-apis/im/v1/messages"

    def fs_send(msg_type, content, receive_id="ou_demo", receive_id_type="user_id"):
        return call("POST", feishu_send + "?receive_id_type=" + receive_id_type,
                    {"receive_id": receive_id, "msg_type": msg_type, "content": content},
                    headers=feishu_auth)[1]

    fs_send("text", json.dumps({
        "text": "你好，这是一条来自 AskForm 的飞书文本消息。\n《员工满意度调查》将于今天 18:00 截止。"
    }, ensure_ascii=False))

    fs_send("post", json.dumps({
        "zh_cn": {
            "title": "问卷提醒",
            "content": [[{"tag": "md", "text": (
                "**请于今天 18:00 前完成问卷**\n\n"
                "> 员工满意度调查 · 预计用时 3 分钟\n\n"
                "- 匿名提交，结果仅用于统计分析\n"
                "- 完成后可查看部门汇总"
            )}]]
        }
    }, ensure_ascii=False))

    fs_send("interactive", json.dumps({
        "schema": "2.0",
        "config": {"update_multi": True},
        "header": {"title": {"tag": "plain_text", "content": "待办提醒"}, "template": "blue"},
        "body": {"elements": [
            {"tag": "markdown", "content": "你有一份新的问卷待填写：\n\n**员工满意度调查**\n截止时间：今天 18:00"},
            {"tag": "button", "text": {"tag": "plain_text", "content": "立即填写"},
             "type": "primary", "behaviors": [{"type": "open_url", "default_url": "https://example.com/form"}]}
        ]}
    }, ensure_ascii=False))

    fs_send("interactive", json.dumps({
        "schema": "2.0",
        "config": {"update_multi": True},
        "header": {"title": {"tag": "plain_text", "content": "统计通知"}, "template": "orange"},
        "body": {"elements": [
            {"tag": "markdown", "content": "问卷收集进度：**68%**\n\n已有 136 / 200 人提交。"},
            {"tag": "button", "text": {"tag": "plain_text", "content": "查看统计"},
             "type": "primary", "behaviors": [{"type": "open_url", "default_url": "https://example.com/report"}]}
        ]}
    }, ensure_ascii=False))

    # 待办任务（未完成）
    call("POST", "/feishu/open-apis/task/v1/tasks?user_id_type=user_id", {
        "rich_summary": "填写员工满意度问卷",
        "rich_description": "请在下班前完成，截止今天 18:00。",
        "follower_ids": ["ou_demo"],
        "due": {"time": int(time.time()) + 86400, "timezone": "Asia/Shanghai", "is_all_day": False},
        "origin": {"href": {"url": "https://example.com/form", "title": "打开问卷"}}
    }, headers=feishu_auth)

    # 待办任务（已完成）
    _, task = call("POST", "/feishu/open-apis/task/v1/tasks?user_id_type=user_id", {
        "rich_summary": "阅读季度安全规范",
        "rich_description": "已完成学习并签署确认。",
        "follower_ids": ["ou_demo"],
        "origin": {"href": {"url": "https://example.com/doc", "title": "查看文档"}}
    }, headers=feishu_auth)
    task_id = task.get("data", {}).get("task", {}).get("id")
    if task_id:
        call("POST", "/feishu/open-apis/task/v1/tasks/%s/complete" % task_id, {}, headers=feishu_auth)

    # 已撤回消息
    recalled = fs_send("text", json.dumps({"text": "这条飞书消息会被撤回，用于演示撤回状态。"}, ensure_ascii=False))
    message_id = recalled.get("data", {}).get("message_id")
    if message_id:
        call("DELETE", "/feishu/open-apis/im/v1/messages/" + message_id, headers=feishu_auth)

    print("==> 注入钉钉消息")
    _, body = call("POST", "/dingtalk/v1.0/oauth2/accessToken",
                   {"appKey": "ding_demo", "appSecret": "demo"})
    ding_token = body["accessToken"]
    ding_open_headers = {"x-acs-dingtalk-access-token": ding_token}

    _, user = call("POST", "/dingtalk/topapi/v2/user/getbymobile?access_token=" +
                   urllib.parse.quote(ding_token),
                   {"mobile": "13800000000", "support_exclusive_account_search": True})
    ding_userid = user.get("result", {}).get("userid", "u_demo")
    ding_unionid = user.get("result", {}).get("unionid", "un_demo")

    def dt_send(msg):
        return call("POST", "/dingtalk/topapi/message/corpconversation/asyncsend_v2", {
            "access_token": ding_token,
            "agent_id": "100001",
            "userid_list": ding_userid,
            "msg": json.dumps(msg, ensure_ascii=False)
        }, form=True)[1]

    dt_send({
        "msgtype": "markdown",
        "markdown": {
            "title": "问卷待办",
            "text": ("### 你有新的问卷待填写\n\n"
                     "**员工满意度调查**\n"
                     "- 截止时间：今天 18:00\n"
                     "- 预计用时：3 分钟\n\n"
                     "> 请点击下方链接进入填写")
        }
    })

    dt_send({
        "msgtype": "action_card",
        "action_card": {
            "title": "待办提醒",
            "markdown": "你有一份 **员工满意度调查** 待完成。\n\n截止时间：今天 18:00",
            "single_title": "立即处理",
            "single_url": "https://example.com/form"
        }
    })

    dt_send({
        "msgtype": "oa",
        "oa": {
            "message_url": "https://example.com/form",
            "pc_message_url": "https://example.com/form",
            "head": {"bgcolor": "4DA9EB", "text": "AskForm"},
            "body": {"title": "员工满意度调查", "content": "请于今天 18:00 前完成问卷。\n提交后可查看部门统计结果。", "author": "AskForm"}
        }
    })

    dt_send({"msgtype": "text", "text": {"content": "这是一条钉钉文本工作通知。"}})

    # 图片消息
    png = make_chart_png()
    _, media = multipart_upload("/dingtalk/media/upload?type=image&access_token=" +
                                urllib.parse.quote(ding_token), "media", "survey.png", png, "image/png")
    media_id = media.get("media_id")
    if media_id:
        dt_send({"msgtype": "image", "image": {"media_id": media_id}})

    # 待办（未完成）
    call("POST", "/dingtalk/v1.0/todo/users/%s/tasks" % ding_userid, {
        "sourceId": "demo_todo_1",
        "subject": "填写员工满意度问卷",
        "description": "请在下班前完成，截止今天 18:00。",
        "creatorId": ding_unionid,
        "executorIds": [ding_userid],
        "participantIds": [ding_userid],
        "dueTime": (int(time.time()) + 86400) * 1000,
        "detailUrl": {"appUrl": "https://example.com/app", "pcUrl": "https://example.com/pc"}
    }, headers=ding_open_headers)

    # 待办（已完成）
    _, todo = call("POST", "/dingtalk/v1.0/todo/users/%s/tasks" % ding_userid, {
        "sourceId": "demo_todo_2",
        "subject": "阅读季度安全规范",
        "description": "已完成学习。",
        "creatorId": ding_unionid,
        "executorIds": [ding_userid],
        "participantIds": [ding_userid],
        "detailUrl": {"appUrl": "https://example.com/doc", "pcUrl": "https://example.com/doc"}
    }, headers=ding_open_headers)
    todo_id = todo.get("id")
    if todo_id:
        call("PUT", "/dingtalk/v1.0/todo/users/%s/tasks/%s" % (ding_userid, todo_id), {
            "subject": "阅读季度安全规范",
            "description": "已完成学习。",
            "done": True
        }, headers=ding_open_headers)

    print("==> 注入企业微信消息")
    _, body = call("GET", "/wecom/cgi-bin/gettoken?corpid=ww_demo&corpsecret=demo")
    wecom_token = body["access_token"]
    wecom_send = "/wecom/cgi-bin/message/send?access_token=" + urllib.parse.quote(wecom_token)

    call("POST", wecom_send, {
        "touser": ding_userid + "|u_002",
        "msgtype": "textcard",
        "agentid": 100001,
        "textcard": {
            "title": "问卷提醒",
            "description": "请于 <div class=\"highlight\">今天 18:00</div> 前完成《员工满意度调查》，预计用时 3 分钟。",
            "url": "https://example.com/form",
            "btntxt": "立即填写"
        }
    })

    call("POST", wecom_send, {
        "touser": ding_userid,
        "msgtype": "markdown",
        "agentid": 100001,
        "markdown": {
            "content": "**问卷提醒**\n> 请于今天 18:00 前完成《员工满意度调查》。\n\n- 匿名提交\n- 结果仅用于统计分析"
        }
    })

    call("POST", wecom_send, {
        "touser": "u_003",
        "msgtype": "text",
        "agentid": 100001,
        "text": {"content": "你好，这是一条企业微信文本消息。"}
    })

    call("POST", wecom_send, {
        "touser": ding_userid + "|u_002",
        "msgtype": "textcard",
        "agentid": 100001,
        "textcard": {
            "title": "统计报告已生成",
            "description": "本次调查共回收 <div class=\"highlight\">136</div> 份问卷，完成率 68%。",
            "url": "https://example.com/report",
            "btntxt": "查看报告"
        }
    })

    _, messages = call("GET", "/api/messages?limit=500")
    counts = messages.get("counts", {})
    print("")
    print("演示数据已注入：共 %s 条（飞书 %s / 钉钉 %s / 企业微信 %s）" % (
        counts.get("all", 0), counts.get("feishu", 0), counts.get("dingtalk", 0), counts.get("wecom", 0)))
    print("打开浏览器访问： http://localhost:5080")


if __name__ == "__main__":
    main()