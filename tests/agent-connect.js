// A connection to an agent, as Matgate opens it, for the tests that set an agent up on a real machine: the WebSocket
// by hand (the wire is in Mat.Desk.Server/Wire/AgentWire.cs), without a package to install.
const crypto = require("crypto");
const https = require("https");

// The socket once the agent took the connection; it stays open until it is destroyed.
exports.connect = (port, token) => new Promise((done, failed) => {
  const request = https.request({
    host: "127.0.0.1", port, path: "/matgate", rejectUnauthorized: false, timeout: 10000,
    headers: { Connection: "Upgrade", Upgrade: "websocket", "Sec-WebSocket-Version": "13", "Sec-WebSocket-Key": crypto.randomBytes(16).toString("base64"), Authorization: "Bearer " + token },
  });
  request.on("upgrade", (_, socket) => { socket.on("error", () => {}); socket.resume(); done(socket); });
  request.on("response", answer => failed(new Error("the agent answered " + answer.statusCode)));
  request.on("timeout", () => request.destroy(new Error("no answer")));
  request.on("error", failed);
  request.end();
});

// One event (no payload): a header of less than 122 bytes, so that the short form of a frame is enough. What a client sends is masked.
exports.send = (socket, op) => {
  const header = Buffer.from(JSON.stringify({ id: 0, kind: "evt", op }));
  const message = Buffer.concat([Buffer.alloc(4), header]);
  message.writeInt32BE(header.length);
  const mask = crypto.randomBytes(4);
  socket.write(Buffer.concat([Buffer.from([0x82, 0x80 | message.length]), mask, message.map((byte, i) => byte ^ mask[i % 4])]));
};
