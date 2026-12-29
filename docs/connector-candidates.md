# Connector candidates

Apps where people report they can't provision users from Microsoft Entra ID because there is no gallery app or SCIM connector. Researched 2026-12-06. Every source below was opened, and the quotes are taken from it.

The list is in priority order. Priority weighs how clear the gap is, whether the app has no SCIM of its own, whether it has a usable user API, and whether you can run it for free to develop against.

**Can I run it for free?**
- **Free** means you can self-host it, or use a free tier or free developer account, with no time limit.
- **Trial** means a time-limited free trial.
- **Paid** means you need a paid license.

| # | App | Website | Free to run? | Source | What they say |
|---|---|---|---|---|---|
| 1 | BookStack | https://www.bookstackapp.com | Free (open source, self-hosted). Has a users REST API. | [GitHub #2701](https://github.com/BookStackApp/BookStack/issues/2701) | Maintainer: "I wouldn't really want to implement SCIM directly into BookStack". They point to the user API and an external SCIM adapter instead. |
| 2 | Zammad | https://zammad.com | Free (open source, self-hosted). Has a users REST API. | [Zammad community, 2024](https://community.zammad.org/t/multiple-identity-provider-with-sso-and-scim-provisioning/14005) | "There is no option in Zammad for this feature". The reply says "It's not possible… use LDAP syncs". |
| 3 | Odoo | https://www.odoo.com | Free (Community edition, self-hosted). Users are managed through the external API. | [Odoo forum](https://www.odoo.com/forum/help-1/user-provisioning-from-azure-243068) | "there is only a connection to SSO on Azure, but no user provisioning." |
| 4 | Proxmox VE | https://www.proxmox.com | Free (self-hosted; the subscription is optional). Users and groups are managed through the REST API. | [Proxmox forum, Aug 2025](https://forum.proxmox.com/threads/microsoft-azure-entra-id-openid-connect-sync-groups.170028/) | With Entra OIDC, "It does not sync any groups", so permissions are assigned by hand. |
| 5 | Grafana OSS | https://grafana.com | Free (open source, self-hosted). Has user and team HTTP APIs. | [Grafana community, Sep 2025](https://community.grafana.com/t/create-teams-users-using-azure-ad-groups-in-oss-version/157765) | "the only option… is manually creating teams and adding users". SCIM only exists in Enterprise and Cloud. |
| 6 | Mattermost | https://mattermost.com | Free (Team Edition, self-hosted). Has a users REST API. | [Mattermost feedback, 2019](https://mattermost.uservoice.com/forums/306457-general/suggestions/38565511-enable-automatic-account-deprovisioning-for-saml) | "SAML currently does not support automatic deprovisioning, and is only possible if AD/LDAP sync is enabled." SAML and LDAP sync are paid features. |
| 7 | Discourse | https://www.discourse.org | Free (open source, self-hosted). Has an Admin users API. | [Discourse Meta, 2024](https://meta.discourse.org/t/add-scim-support-as-service-provider/328042) | SCIM is requested, and a long-time community member replies "I don't imagine that it would ever become part of core." A [third-party plugin](https://meta.discourse.org/t/scim-plugin/336743) exists but has only been tested with Keycloak and Authentik. |
| 8 | HubSpot | https://www.hubspot.com | Free (free CRM account or free developer test account). Users are managed through the user provisioning API. | [HubSpot Ideas](https://community.hubspot.com/t5/HubSpot-Ideas/Provision-Users-with-Azure-AD/idc-p/957888/highlight/true) | "this has been in the queue since 2022 and no traction". Its SCIM only works through Okta. |
| 9 | Huntress | https://www.huntress.com | Trial (free trial). The [user management API](https://feedback.huntress.com/changelog/new-api-for-user-management) can create, update and delete users. | [Huntress feedback, Apr 2026](https://feedback.huntress.com/account-organization-user-management/p/add-scim-provisioning-support-for-the-huntress-management-console) | It has SAML but no SCIM, which forces manual account work "for anyone running Entra ID as their IdP." |
| 10 | Jira Data Center | https://www.atlassian.com/software/jira | Paid. Atlassian says existing customers can trial Data Center through their account representative, and [developer licenses](https://confluence.atlassian.com/jirakb/how-to-get-a-jira-developer-license-744526918.html) require a commercial license. | [JSWSERVER-26875, Jul 2026](https://jira.atlassian.com/browse/JSWSERVER-26875) | "What is missing is a native user directory connector that can connect to Microsoft Entra ID". Paid Marketplace apps (such as miniOrange) already offer SCIM. |
| 11 | Confluence Data Center | https://www.atlassian.com/software/confluence | Paid (same licensing as Jira Data Center). | [CONFSERVER-66492, 2021](https://jira.atlassian.com/browse/CONFSERVER-66492) | "Azure SCIM provisioning would help greatly with user management". Atlassian [says](https://community.atlassian.com/forums/Data-Center-articles/SCIM-for-User-Provisioning-We-Need-Your-Feedback/ba-p/3074851) it is "considering prioritizing this feature" with no timeline. |
| 12 | ManageEngine ServiceDesk Plus Cloud | https://www.manageengine.com | Trial (free trial). Has a v3 REST API for users and technicians. | [ManageEngine Pitstop](https://pitstop.manageengine.com/portal/en/community/topic/automatic-user-provisioning-with-azure-ad) | "The current Provisioning app only works with on-prem AD" |
| 13 | Chamilo LMS | https://chamilo.org | Free (open source, self-hosted). Its user web services are limited, so check them before building. | [GitHub #3982](https://github.com/chamilo/chamilo-lms/issues/3982) | SCIM is requested because "this would allow for a better integration with Azure AD." |
| 14 | Orchard Core | https://orchardcore.net | Free (open source). It has no standard user REST API, so each site would need its own module. | [GitHub #13067](https://github.com/OrchardCMS/OrchardCore/issues/13067) | Asks for SCIM user and group sync "where for example Azure AD is used". |

## Notes

- **Strongest fits:** BookStack, Zammad, Odoo, Proxmox VE and Grafana OSS. All are free to self-host, have a usable user API, and have no SCIM today.
- **Weaker fits:**
  - The Mattermost and Discourse requests don't name Entra specifically.
  - HubSpot already has SCIM, but only for Okta.
  - Jira and Confluence Data Center need a paid license, and paid Marketplace SCIM apps already exist.
  - Orchard Core is a framework, so each site built on it differs.
- **Checked and dropped, because they now support SCIM natively:** n8n (Enterprise, since 2.50), Document360, Retool, GLPI (through the paid GLPI Network plugin), OpenProject (Enterprise add-on), Zulip, Calendly and Freshdesk (Enterprise).
- **Could not verify:** Moodle (the forum page could not be read; a community [user provisioning plugin](https://github.com/catalyst/moodle-local_user_provisioning) may already cover it), Rocket.Chat (no public source found) and Langfuse (page could not be read).
