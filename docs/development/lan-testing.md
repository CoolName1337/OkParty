# Testing OkParty on a phone over the local network

The Vite development server and the API are both bound to all network interfaces in the Development launch profile.

1. Start the infrastructure containers from the repository root:

   ```powershell
   docker compose up -d postgres redis
   ```

2. Start the API from the repository root (or use the API project as the working directory):

   ```powershell
   dotnet run --project src/backend/OkParty.Api
   ```

   The API listens on `http://0.0.0.0:5000`.

3. In another terminal, start Vite:

   ```powershell
   cd frontend
   npm install
   npm run dev
   ```

   Vite listens on `0.0.0.0:5173`. Its `/api` and `/hubs` proxies forward HTTP and SignalR/WebSocket traffic to `http://localhost:5000`.

4. Find the PC's LAN IPv4 address with `ipconfig`, then open `http://<PC-LAN-IP>:5173` on a phone connected to the same Wi-Fi network.

5. If the phone cannot open the page, allow Node.js/Vite (TCP 5173) through Windows Defender Firewall on the Private network. The browser uses Vite as the same-origin entry point; the API proxy runs on the PC, so the phone does not need direct access to port 5000.

Do not use `localhost` in the phone's browser: on the phone, localhost refers to the phone itself. Keep the Vite proxy target as `localhost:5000` because the proxy executes on the PC.

This is a local-development setup only. For a real deployment, use a reverse proxy and HTTPS rather than exposing the development servers.
