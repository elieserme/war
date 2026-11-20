from django.urls import path

from accounts import permissions, views

urlpatterns = [
    path("v1/auth/signup", views.Signup.as_view()),
    path("v1/auth/signin", views.Signin.as_view()),
    path("v1/auth/refresh", views.Refresh.as_view()),
    path("v1/auth/signout", views.Signout.as_view()),
    path("v1/auth/recover-password", views.RecoverPassword.as_view()),
    path("v1/auth/reset-password", views.ResetPassword.as_view()),
    path("v1/auth/change-password", views.ChangePassword.as_view()),
    path("v1/auth/me", views.Me.as_view()),
    path("v1/auth/switch-tenant", views.SwitchTenant.as_view()),
    path("v1/auth/sessions", views.Sessions.as_view()),
    path("v1/auth/sessions/<str:family_id>", views.EndSession.as_view()),
    path("v1/permissions", permissions.Permissions.as_view()),
]

from accounts import users  # noqa: E402
from accounts.roles import ROLE  # noqa: E402
from core.resources import routes  # noqa: E402

urlpatterns += [
    path("v1/auth/invitations/<str:token>", users.InvitationLink.as_view()),
    path("v1/auth/invitations/<str:token>/accept", users.AcceptInvitation.as_view()),
    path("v1/users", users.Users.as_view()),
    path("v1/users/invitations", users.Invitations.as_view()),
    path("v1/users/invitations/<str:id>/resend", users.InvitationResend.as_view()),
    path("v1/users/invitations/<str:id>", users.InvitationRevoke.as_view()),
    path("v1/users/<str:id>", users.UserItem.as_view()),
    path("v1/users/<str:id>/revisions", users.UserRevisions.as_view()),
    *routes("roles", ROLE),
]

from accounts import company  # noqa: E402

urlpatterns += [
    path("v1/auth/me/avatar", company.Avatar.as_view()),
    path("v1/companies/current", company.CurrentCompany.as_view()),
    path("v1/companies/current/logo", company.Logo.as_view()),
]

from accounts import mfa  # noqa: E402

urlpatterns += [
    path("v1/auth/mfa", mfa.Status.as_view()),
    path("v1/auth/mfa/verify", mfa.Verify.as_view()),
    path("v1/auth/mfa/setup", mfa.Setup.as_view()),
    path("v1/auth/mfa/enable", mfa.Enable.as_view()),
    path("v1/auth/mfa/disable", mfa.Disable.as_view()),
    path("v1/auth/mfa/recovery-codes", mfa.NewRecoveryCodes.as_view()),
    path("v1/users/<str:id>/reset-mfa", mfa.ResetMember.as_view()),
    path("v1/platform/users/<str:id>/reset-mfa", mfa.PlatformReset.as_view()),
]
