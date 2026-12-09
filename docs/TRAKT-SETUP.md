# Connecting Markt to Trakt

From v0.16.0 Markt connects with its own built-in Trakt app (`AppInfo.DefaultClientId`), so a normal user only presses **Connect** and
approves the code at trakt.tv/activate. Markt has no server; nothing is shared with the author. The rest of this page is for people who
want to use **their own** Trakt app instead (paste its Client ID in the optional box on the Connection page).
While the built-in app is a Development app, only its owner and up to 16 invited people can sign in; Production access lifts that.

In the Markt window you do steps 4 and 5 on the **Connection** page: paste the Client ID, press **Connect**, and enter the
shown code at trakt.tv/activate. The same page has the connection method (automatic / split handshake / normal / proxy) with a
**Test** button, and **Disconnect**. The console tools in `tools\` do the same with `setup` and `login`.

1. Sign in at https://trakt.tv with the account you want Markt to update.
   Apps created in Trakt's developer portal can only be authorized by their owner (or accounts on the app's allow list),
   so create the app with the SAME account you will sign in with.
2. Open https://developer.trakt.tv, create a new app and give it any name (for example "Markt").
3. If the form asks for a redirect URI, enter `urn:ietf:wg:oauth:2.0:oob` (Markt uses the device-code login and never
   opens a redirect). Trakt may show a warning about it; that is expected. If permission options are shown, allow scrobbling/sync.
4. Copy the app's **Client ID**. Since 2026-10-01 Trakt no longer issues a client secret to new apps, and Markt does not need one.
5. In Markt (or `tools\Markt.TraktTool`): `setup`, paste the Client ID, then `login`.
   Markt shows a short code; open the address it prints, enter the code, approve.

Where things are stored (per Windows user): `%LOCALAPPDATA%\Markt\settings.json` (Client ID, not secret) and
`%LOCALAPPDATA%\Markt\trakt-token.bin` (your sign-in, encrypted with Windows DPAPI).
To disconnect: `logout` (revokes the token at Trakt and deletes the local file).
