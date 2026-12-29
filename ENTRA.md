# Microsoft sign-in for Letter

Letter 0.3.12 and later include a public Microsoft application ID. You can add a mailbox without registering an app. Letter keeps the registration associated with any existing or imported sign-ins. If you have an older version, update Letter before adding your first account.

## Sign in on each computer

1. Open **Settings → Accounts → Add account**. Enter a display name if you like. If an older build asks for a **Client ID**, use your existing application ID or follow the steps below.
2. Select **Sign in with Microsoft**. Choose the intended account in your browser, review the publisher and requested access, and return to Letter after sign-in. Repeat **Add account** for the other mailbox. Letter reuses the registration.
3. To share pins and preferences, enable **Settings → Device sync** separately for each mailbox on both computers. Use the same account for appearance on both. Drafts and signature text stay on the computer where you write them.

If Microsoft reports a redirect mismatch, check the URI on the **Mobile and desktop applications** platform of the exact registration shown by the client ID. If one organization blocks the sign-in, ask that organization's administrator to review its consent policy. A GoDaddy domain by itself does not establish that a mailbox uses Exchange Online.

## Use your own Microsoft registration (optional)

1. Sign in to the [Microsoft Entra admin center](https://entra.microsoft.com/) with a work or school account allowed to register applications. Switch to the directory that should own the registration. Open **Entra ID → App registrations → New registration**.
2. Name it **Letter**. Choose **Any Entra ID tenant + Personal Microsoft accounts** for Hotmail, Outlook.com and Microsoft 365 work mail, including Exchange Online through GoDaddy. Some tenants show a longer label mentioning both organizational directories and personal Microsoft accounts. A single-tenant registration would exclude Hotmail. [Microsoft’s account type guide](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app)
3. Under **Redirect URI**, choose **Public client/native (mobile & desktop)** and enter exactly `http://localhost`. Leave the optional service management reference blank. Select **Register**. If you skipped the redirect, open **Authentication → Add a platform → Mobile and desktop applications**, add the custom URI and save. Letter uses the system browser. [Microsoft’s desktop redirect instructions](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-configuration)
4. Open **API permissions → Add a permission → Microsoft Graph → Delegated permissions**. Keep `User.Read` and add `Mail.ReadWrite` and `Mail.Send`, then select **Add permissions**. Leave application permissions empty. Your organization may require an administrator to approve access. [Microsoft Graph permissions](https://learn.microsoft.com/en-us/graph/permissions-reference#mailreadwrite)
5. Open **Overview** and copy **Application (client) ID**. The directory ID and object ID are different values. Do not create a client secret. Leave the separate **Allow public client flows** setting at its default for this browser-based authorization code flow. [Microsoft’s guidance for public clients](https://learn.microsoft.com/en-us/entra/identity-platform/msal-client-applications)

To use a different registration on a fresh profile, set the `LETTER_CLIENT_ID` environment variable to its Application (client) ID before starting Letter. A saved or imported registration takes priority. All mailboxes in one profile share the same registration.

## What the permissions allow

| Delegated permission | What Letter uses it for |
| --- | --- |
| [User.Read](https://learn.microsoft.com/en-us/graph/permissions-reference#userread) | Identify the signed-in mailbox. |
| [Mail.ReadWrite](https://learn.microsoft.com/en-us/graph/permissions-reference#mailreadwrite) | Read, search, update, move and delete messages, upload files after Send, and store optional settings in a mailbox property. |
| [Mail.Send](https://learn.microsoft.com/en-us/graph/permissions-reference#mailsend) | Send as the signed-in user. |

Microsoft's sign-in library manages token renewal. Letter stores the token cache using Windows user protection. Keep tokens, passwords and cache files private.

## If you plan to distribute Letter

Use a dedicated publisher-owned registration for public builds. Everyone who signs in through that registration uses its public client ID. Users authenticate with their own accounts and each organization controls consent. An ID embedded in a desktop application is visible and is unsuitable as a secret. [Microsoft’s client types](https://learn.microsoft.com/en-us/entra/identity-platform/msal-client-applications)

If you distribute your own build, set `MicrosoftAccounts.DefaultClientId` in [Accounts.cs](prototypes/rust-letter/live/mail/Accounts.cs) to your registration’s public application ID.

For a verified publisher badge, review [Microsoft’s eligibility requirements](https://learn.microsoft.com/en-us/entra/identity-platform/publisher-verification-overview). Use a verified publisher domain and an eligible global Microsoft AI Cloud Partner Program account linked to the tenant. In **App registrations → Letter → Branding & properties**, enter the global Partner ID under publisher verification and complete verification. Some organizations restrict consent to verified publishers. Verification alone cannot override an organization’s policies. [Microsoft’s verification steps](https://learn.microsoft.com/en-us/entra/identity-platform/mark-app-as-publisher-verified)
