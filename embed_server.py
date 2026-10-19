# -*- coding: utf-8 -*-
"""
向量编码服务
加载 bge-small-zh 模型，提供 HTTP 接口把文本转成向量。
C# 那边通过 HTTP 调用，不用反复加载模型。
"""
import json
import sys
import threading
from http.server import HTTPServer, BaseHTTPRequestHandler

MODEL_DIR = r"D:\models\bge-small-zh"
PORT = 8081

print("正在加载模型...", flush=True)
try:
    from sentence_transformers import SentenceTransformer
    model = SentenceTransformer(MODEL_DIR, device="cpu")
    print("模型加载完成", flush=True)
except Exception as e:
    print("模型加载失败: %s" % e, flush=True)
    sys.exit(1)

lock = threading.Lock()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        pass

    def do_GET(self):
        if self.path == "/health":
            body = b'{"status":"ok"}'
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        else:
            self.send_response(404)
            self.end_headers()

    def do_POST(self):
        try:
            length = int(self.headers.get("Content-Length", 0))
            raw = self.rfile.read(length).decode("utf-8")
            data = json.loads(raw)
            texts = data.get("texts", [])
            if not isinstance(texts, list):
                texts = [str(texts)]
            if not texts:
                texts = [""]
            with lock:
                vecs = model.encode(texts, normalize_embeddings=True).tolist()
            resp = json.dumps({"vectors": vecs}, ensure_ascii=False).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(resp)))
            self.end_headers()
            self.wfile.write(resp)
        except Exception as e:
            resp = json.dumps({"error": str(e)}).encode("utf-8")
            self.send_response(500)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(resp)))
            self.end_headers()
            self.wfile.write(resp)


if __name__ == "__main__":
    print("监听 http://127.0.0.1:%d" % PORT, flush=True)
    HTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
