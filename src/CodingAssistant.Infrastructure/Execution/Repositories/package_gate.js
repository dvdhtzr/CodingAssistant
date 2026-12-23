// The only way out for a container that downloads packages: two package sites, encrypted, nothing else.
// It passes the encrypted bytes on and cannot read them. Everything it does not know is refused.
const http = require('node:http');
const net = require('node:net');
const allowed = new Map([
  ['api.nuget.org:443', 'api.nuget.org'],
  ['registry.npmjs.org:443', 'registry.npmjs.org'],
]);
const server = http.createServer((request, response) => {
  response.writeHead(403);
  response.end();
});
server.on('connect', (request, client, head) => {
  client.on('error', () => client.destroy());
  const host = allowed.get(request.url);
  if (!host) {
    client.end('HTTP/1.1 403 Forbidden\r\n\r\n');
    return;
  }
  const site = net.connect(443, host, () => {
    client.write('HTTP/1.1 200 Connection Established\r\n\r\n');
    site.write(head);
    site.pipe(client);
    client.pipe(site);
  });
  site.on('error', () => client.destroy());
  client.on('close', () => site.destroy());
});
server.on('clientError', (error, socket) => socket.destroy());
server.listen(3128, '0.0.0.0', () => console.log('READY'));
