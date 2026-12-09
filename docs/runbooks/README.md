# AlwaysBlue runbooks

Short, step-by-step guides for the jobs technicians do with AlwaysBlue. Each one
says what you need before you start, the steps, and how to check the result.

| Runbook | When |
|---|---|
| [Install the service](install-the-service.md) | AlwaysBlue should run on its own schedule on a machine, as a Windows service the GUI shares its data with |
| [Onboard an app](onboard-an-app.md) | A supported app should be kept current automatically |
| [Author a template bundle](author-a-template-bundle.md) | The app needs its own install logic, detection or transforms (not a built-in template) |
| [Add an app function](add-an-app-function.md) | The vendor is not in Evergreen's catalog |
| [Add a Prepare verb](add-a-prepare-verb.md) | A vendor download needs a step the eight verbs cannot do |
| [Rotate credentials](rotate-credentials.md) | A tenant secret, certificate or SMTP password changes |
| [Recover a failed run](recover-a-failed-run.md) | An app shows Failed in Apps or in the run summary |
| [Hold an update back](hold-an-update-back.md) | A version must not be taken, or nothing should change for a while |
| [Publish a Microsoft Store app](publish-a-store-app.md) | A Store app should be in Intune for evaluation, with nothing to package |
| [Set an app's details and icon](set-an-apps-details.md) | One app needs its own publisher, description, homepage or icon (a custom app), in the Catalog and in Intune |
| [Maintain the icon list](maintain-the-icon-list.md) | Many apps share one list of icons, or a list from elsewhere is used |
| [Watch the Event Log](watch-the-event-log.md) | The service runs unattended and a monitor should alert on failed runs |

Words used throughout: an **app policy** is `catalog\<Name>.json` (one per app,
edited in the Apps view); a **bundle** is a folder with `Script\Config.json`
that the Wrapp GUI can open; a **template bundle** is the bundle new versions
start from; a **package** is the `.intunewin`; a **run** is one pass of the
stages Discover, Acquire, Prepare, Package, Publish, Notify.
