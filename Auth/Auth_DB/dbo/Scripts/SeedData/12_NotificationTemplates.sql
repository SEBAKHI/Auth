-- Notification Templates Seed Data
-- The 22 system templates in the default design, each with version 1
-- published and all 7 language translations. Class names match the styles defined by
-- the default email layout (11_NotificationLayouts.sql).
-- Guarded per template id so admin-created versions are never clobbered on re-publish.
-- BodyText is left NULL everywhere: the plain-text alternative is derived from BodyHtml.

-- ============================================================
-- Template 1: email-verification (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000001')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000001', '40000000-0000-0000-0000-000000000001', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000001', '42000000-0000-0000-0000-000000000001', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0001-000000000001', '43000000-0000-0000-0000-000000000001', N'en', N'Verify Your Email Address',
N'<div class="header">
    <p class="eyebrow">Email verification</p>
    <h1>Confirm your email address</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Enter the code below to confirm your email address. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you did not request this code, you can safely ignore this email. Never share this code with anyone — {{ Platform.Name }} will never ask you for it.</p>
</div>'),
    ('44000000-0000-0000-0001-000000000002', '43000000-0000-0000-0000-000000000001', N'ar', N'تأكيد عنوان بريدك الإلكتروني',
N'<div class="header">
    <p class="eyebrow">التحقق من البريد الإلكتروني</p>
    <h1>تأكيد عنوان بريدك الإلكتروني</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">أدخل الرمز أدناه لتأكيد عنوان بريدك الإلكتروني. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا لم تطلب هذا الرمز، يمكنك تجاهل هذا البريد الإلكتروني بأمان. لا تشارك هذا الرمز مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا.</p>
</div>'),
    ('44000000-0000-0000-0001-000000000003', '43000000-0000-0000-0000-000000000001', N'tr', N'E-posta Adresinizi Doğrulayın',
N'<div class="header">
    <p class="eyebrow">E-posta doğrulama</p>
    <h1>E-posta adresinizi onaylayın</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">E-posta adresinizi onaylamak için aşağıdaki kodu girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Bu kodu siz talep etmediyseniz bu e-postayı güvenle yok sayabilirsiniz. Bu kodu asla kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden hiçbir zaman istemez.</p>
</div>'),
    ('44000000-0000-0000-0001-000000000004', '43000000-0000-0000-0000-000000000001', N'fr', N'Vérifiez votre adresse e-mail',
N'<div class="header">
    <p class="eyebrow">Vérification de l''e-mail</p>
    <h1>Confirmez votre adresse e-mail</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Saisissez le code ci-dessous pour confirmer votre adresse e-mail. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''avez pas demandé ce code, vous pouvez ignorer cet e-mail en toute sécurité. Ne partagez jamais ce code — {{ Platform.Name }} ne vous le demandera jamais.</p>
</div>'),
    ('44000000-0000-0000-0001-000000000005', '43000000-0000-0000-0000-000000000001', N'zh', N'验证您的邮箱地址',
N'<div class="header">
    <p class="eyebrow">邮箱验证</p>
    <h1>确认您的邮箱地址</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">请输入以下验证码以确认您的邮箱地址。验证码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果您并未请求此验证码，请放心忽略此邮件。请勿与任何人分享此验证码 — {{ Platform.Name }} 绝不会向您索取。</p>
</div>'),
    ('44000000-0000-0000-0001-000000000006', '43000000-0000-0000-0000-000000000001', N'ur', N'اپنا ای میل ایڈریس تصدیق کریں',
N'<div class="header">
    <p class="eyebrow">ای میل کی تصدیق</p>
    <h1>اپنے ای میل ایڈریس کی تصدیق کریں</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">اپنے ای میل ایڈریس کی تصدیق کے لیے نیچے دیا گیا کوڈ درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ نے یہ کوڈ نہیں مانگا تو آپ اس ای میل کو بحفاظت نظر انداز کر سکتے ہیں۔ یہ کوڈ کبھی کسی کے ساتھ شیئر نہ کریں — {{ Platform.Name }} کبھی آپ سے یہ کوڈ نہیں مانگے گا۔</p>
</div>'),
    ('44000000-0000-0000-0001-000000000007', '43000000-0000-0000-0000-000000000001', N'fa', N'تأیید آدرس ایمیل شما',
N'<div class="header">
    <p class="eyebrow">تأیید ایمیل</p>
    <h1>آدرس ایمیل خود را تأیید کنید</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">برای تأیید آدرس ایمیل خود، کد زیر را وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر شما این کد را درخواست نکرده‌اید، می‌توانید با خیال راحت این ایمیل را نادیده بگیرید. این کد را هرگز با کسی به اشتراک نگذارید — {{ Platform.Name }} هرگز آن را از شما نمی‌خواهد.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000001'
    WHERE [Id] = '42000000-0000-0000-0000-000000000001';

    PRINT 'Created email-verification template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'email-verification template already exists';
END
GO

-- ============================================================
-- Template 2: password-reset (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000002')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000002', '40000000-0000-0000-0000-000000000002', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000002', '42000000-0000-0000-0000-000000000002', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0002-000000000001', '43000000-0000-0000-0000-000000000002', N'en', N'Reset Your Password',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Reset your password</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">We received a request to reset the password for your account. Click the button below to choose a new one. This link is valid for {{ ExpirationMinutes }} minutes.</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">Reset password</a>
</div>
<p class="link-fallback">If the button does not work, copy and paste this link into your browser:</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">Didn''t request this?</p>
    <p class="notice-text">You can safely ignore this email — your password will stay unchanged.</p>
</div>'),
    ('44000000-0000-0000-0002-000000000002', '43000000-0000-0000-0000-000000000002', N'ar', N'إعادة تعيين كلمة المرور',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>إعادة تعيين كلمة المرور</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">تلقينا طلبًا لإعادة تعيين كلمة المرور الخاصة بحسابك. انقر على الزر أدناه لاختيار كلمة مرور جديدة. هذا الرابط صالح لمدة {{ ExpirationMinutes }} دقيقة.</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">إعادة تعيين كلمة المرور</a>
</div>
<p class="link-fallback">إذا لم يعمل الزر، انسخ الرابط التالي والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">لم تطلب هذا؟</p>
    <p class="notice-text">يمكنك تجاهل هذا البريد الإلكتروني بأمان — ستبقى كلمة المرور الخاصة بك دون تغيير.</p>
</div>'),
    ('44000000-0000-0000-0002-000000000003', '43000000-0000-0000-0000-000000000002', N'tr', N'Şifrenizi Sıfırlayın',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Şifrenizi sıfırlayın</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Hesabınızın şifresini sıfırlama talebi aldık. Yeni bir şifre belirlemek için aşağıdaki düğmeye tıklayın. Bu bağlantı {{ ExpirationMinutes }} dakika boyunca geçerlidir.</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">Şifreyi sıfırla</a>
</div>
<p class="link-fallback">Düğme çalışmıyorsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">Bunu siz talep etmediniz mi?</p>
    <p class="notice-text">Bu e-postayı güvenle yok sayabilirsiniz — şifreniz değişmeden kalacaktır.</p>
</div>'),
    ('44000000-0000-0000-0002-000000000004', '43000000-0000-0000-0000-000000000002', N'fr', N'Réinitialisez votre mot de passe',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Réinitialisez votre mot de passe</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Nous avons reçu une demande de réinitialisation du mot de passe de votre compte. Cliquez sur le bouton ci-dessous pour en choisir un nouveau. Ce lien est valable pendant {{ ExpirationMinutes }} minutes.</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">Réinitialiser le mot de passe</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez et collez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">Vous n''êtes pas à l''origine de cette demande ?</p>
    <p class="notice-text">Vous pouvez ignorer cet e-mail en toute sécurité — votre mot de passe restera inchangé.</p>
</div>'),
    ('44000000-0000-0000-0002-000000000005', '43000000-0000-0000-0000-000000000002', N'zh', N'重置您的密码',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>重置您的密码</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">我们收到了重置您账户密码的请求。请点击下方按钮设置新密码。此链接在 {{ ExpirationMinutes }} 分钟内有效。</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">重置密码</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将以下链接复制并粘贴到浏览器中：</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">不是您本人操作？</p>
    <p class="notice-text">您可以放心忽略此邮件 — 您的密码将保持不变。</p>
</div>'),
    ('44000000-0000-0000-0002-000000000006', '43000000-0000-0000-0000-000000000002', N'ur', N'اپنا پاس ورڈ ری سیٹ کریں',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ سیکیورٹی</p>
    <h1>اپنا پاس ورڈ ری سیٹ کریں</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">ہمیں آپ کے اکاؤنٹ کا پاس ورڈ ری سیٹ کرنے کی درخواست موصول ہوئی ہے۔ نیا پاس ورڈ منتخب کرنے کے لیے نیچے دیے گئے بٹن پر کلک کریں۔ یہ لنک {{ ExpirationMinutes }} منٹ تک کارآمد ہے۔</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">پاس ورڈ ری سیٹ کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کر کے اپنے براؤزر میں پیسٹ کریں:</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">یہ درخواست آپ نے نہیں کی؟</p>
    <p class="notice-text">آپ اس ای میل کو بحفاظت نظر انداز کر سکتے ہیں — آپ کا پاس ورڈ تبدیل نہیں ہوگا۔</p>
</div>'),
    ('44000000-0000-0000-0002-000000000007', '43000000-0000-0000-0000-000000000002', N'fa', N'بازنشانی رمز عبور',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>بازنشانی رمز عبور</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">درخواستی برای بازنشانی رمز عبور حساب شما دریافت کردیم. برای انتخاب رمز عبور جدید روی دکمه زیر کلیک کنید. این پیوند تا {{ ExpirationMinutes }} دقیقه معتبر است.</p>
<div class="button-container">
    <a class="button" href="{{ ResetLink }}">بازنشانی رمز عبور</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود جای‌گذاری کنید:</p>
<div class="link-box"><a href="{{ ResetLink }}">{{ ResetLink }}</a></div>
<div class="notice">
    <p class="notice-title">این درخواست از شما نبود؟</p>
    <p class="notice-text">می‌توانید با خیال راحت این ایمیل را نادیده بگیرید — رمز عبور شما بدون تغییر باقی می‌ماند.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000002'
    WHERE [Id] = '42000000-0000-0000-0000-000000000002';

    PRINT 'Created password-reset template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'password-reset template already exists';
END
GO

-- ============================================================
-- Template 3: organization-invitation (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000003')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000003', '40000000-0000-0000-0000-000000000003', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000003', '42000000-0000-0000-0000-000000000003', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0003-000000000001', '43000000-0000-0000-0000-000000000003', N'en', N'You''re Invited to Join {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">Invitation</p>
    <h1>Join {{ OrganizationName }}</h1>
</div>
<p class="message">Hello,</p>
<p class="message"><strong>{{ InviterName }}</strong> has invited you to join <strong>{{ OrganizationName }}</strong> on {{ Platform.Name }}.</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">Accept invitation</a>
</div>
<p class="link-fallback">If the button does not work, copy and paste this link into your browser:</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">Or enter this invitation code on the invitation page:</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">This invitation expires on {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC.</p>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you weren''t expecting this invitation, you can safely ignore this email.</p>
</div>'),
    ('44000000-0000-0000-0003-000000000002', '43000000-0000-0000-0000-000000000003', N'ar', N'أنت مدعو للانضمام إلى {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">دعوة</p>
    <h1>انضم إلى {{ OrganizationName }}</h1>
</div>
<p class="message">مرحبًا،</p>
<p class="message">قام <strong>{{ InviterName }}</strong> بدعوتك للانضمام إلى <strong>{{ OrganizationName }}</strong> على {{ Platform.Name }}.</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">قبول الدعوة</a>
</div>
<p class="link-fallback">إذا لم يعمل الزر، انسخ الرابط التالي والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">أو أدخل رمز الدعوة التالي في صفحة الدعوة:</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">تنتهي صلاحية هذه الدعوة في {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC.</p>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا لم تكن تتوقع هذه الدعوة، يمكنك تجاهل هذا البريد الإلكتروني بأمان.</p>
</div>'),
    ('44000000-0000-0000-0003-000000000003', '43000000-0000-0000-0000-000000000003', N'tr', N'{{ OrganizationName }} organizasyonuna katılmaya davet edildiniz',
N'<div class="header">
    <p class="eyebrow">Davet</p>
    <h1>{{ OrganizationName }} ekibine katılın</h1>
</div>
<p class="message">Merhaba,</p>
<p class="message"><strong>{{ InviterName }}</strong>, sizi {{ Platform.Name }} üzerinde <strong>{{ OrganizationName }}</strong> ekibine katılmaya davet etti.</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">Daveti kabul et</a>
</div>
<p class="link-fallback">Düğme çalışmıyorsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">Veya bu davet kodunu davet sayfasına girin:</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">Bu davetin süresi {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC tarihinde dolacaktır.</p>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Bu daveti beklemiyorduysanız bu e-postayı güvenle yok sayabilirsiniz.</p>
</div>'),
    ('44000000-0000-0000-0003-000000000004', '43000000-0000-0000-0000-000000000003', N'fr', N'Vous êtes invité à rejoindre {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">Invitation</p>
    <h1>Rejoignez {{ OrganizationName }}</h1>
</div>
<p class="message">Bonjour,</p>
<p class="message"><strong>{{ InviterName }}</strong> vous a invité à rejoindre <strong>{{ OrganizationName }}</strong> sur {{ Platform.Name }}.</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">Accepter l''invitation</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez et collez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">Ou saisissez ce code d''invitation sur la page d''invitation :</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">Cette invitation expire le {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC.</p>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''attendiez pas cette invitation, vous pouvez ignorer cet e-mail en toute sécurité.</p>
</div>'),
    ('44000000-0000-0000-0003-000000000005', '43000000-0000-0000-0000-000000000003', N'zh', N'邀请您加入{{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">邀请</p>
    <h1>加入 {{ OrganizationName }}</h1>
</div>
<p class="message">您好：</p>
<p class="message"><strong>{{ InviterName }}</strong> 邀请您在 {{ Platform.Name }} 上加入 <strong>{{ OrganizationName }}</strong>。</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">接受邀请</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将以下链接复制并粘贴到浏览器中：</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">或在邀请页面输入此邀请码：</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">此邀请将于 {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC 失效。</p>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果您并未预期收到此邀请，请放心忽略此邮件。</p>
</div>'),
    ('44000000-0000-0000-0003-000000000006', '43000000-0000-0000-0000-000000000003', N'ur', N'آپ کو {{ OrganizationName }} میں شامل ہونے کی دعوت دی گئی ہے',
N'<div class="header">
    <p class="eyebrow">دعوت</p>
    <h1>{{ OrganizationName }} میں شامل ہوں</h1>
</div>
<p class="message">سلام،</p>
<p class="message"><strong>{{ InviterName }}</strong> نے آپ کو {{ Platform.Name }} پر <strong>{{ OrganizationName }}</strong> میں شامل ہونے کی دعوت دی ہے۔</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">دعوت قبول کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کر کے اپنے براؤزر میں پیسٹ کریں:</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">یا یہ دعوتی کوڈ دعوت کے صفحے پر درج کریں:</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">اس دعوت کی میعاد {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC کو ختم ہو جائے گی۔</p>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ کو اس دعوت کی توقع نہیں تھی تو آپ اس ای میل کو بحفاظت نظر انداز کر سکتے ہیں۔</p>
</div>'),
    ('44000000-0000-0000-0003-000000000007', '43000000-0000-0000-0000-000000000003', N'fa', N'شما برای پیوستن به {{ OrganizationName }} دعوت شده‌اید',
N'<div class="header">
    <p class="eyebrow">دعوت</p>
    <h1>به {{ OrganizationName }} بپیوندید</h1>
</div>
<p class="message">سلام،</p>
<p class="message"><strong>{{ InviterName }}</strong> شما را به پیوستن به <strong>{{ OrganizationName }}</strong> در {{ Platform.Name }} دعوت کرده است.</p>
<div class="button-container">
    <a class="button" href="{{ InvitationLink }}">پذیرش دعوت</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود جای‌گذاری کنید:</p>
<div class="link-box"><a href="{{ InvitationLink }}">{{ InvitationLink }}</a></div>
<p class="message">یا این کد دعوت را در صفحه دعوت وارد کنید:</p>
<div class="code-container">
    <div class="token-code">{{ InvitationToken }}</div>
</div>
<p class="muted">این دعوت‌نامه در {{ ExpiresAt | date: "%Y-%m-%d %H:%M" }} UTC منقضی می‌شود.</p>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر انتظار این دعوت‌نامه را نداشتید، می‌توانید با خیال راحت این ایمیل را نادیده بگیرید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000003'
    WHERE [Id] = '42000000-0000-0000-0000-000000000003';

    PRINT 'Created organization-invitation template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'organization-invitation template already exists';
END
GO

-- ============================================================
-- Template 4: ownership-transfer-code (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000005')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000005', '40000000-0000-0000-0000-000000000005', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000005', '42000000-0000-0000-0000-000000000005', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0005-000000000001', '43000000-0000-0000-0000-000000000005', N'en', N'Ownership transfer code for {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">Ownership transfer</p>
    <h1>Confirm the ownership transfer</h1>
</div>
<p class="message">Hello {{ TargetName }},</p>
<p class="message"><strong>{{ OwnerName }}</strong> wants to transfer ownership of the organization <strong>{{ OrganizationName }}</strong> to you. Share the code below with {{ OwnerName }} to approve the transfer — entering it completes the handover. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you do not want to become the owner of this organization, ignore this email and do not share the code with anyone. {{ Platform.Name }} will never ask you for it.</p>
</div>'),
    ('44000000-0000-0000-0005-000000000002', '43000000-0000-0000-0000-000000000005', N'ar', N'رمز تأكيد نقل ملكية {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">نقل الملكية</p>
    <h1>تأكيد نقل الملكية</h1>
</div>
<p class="message">مرحبًا {{ TargetName }}،</p>
<p class="message">يرغب <strong>{{ OwnerName }}</strong> في نقل ملكية منظمة <strong>{{ OrganizationName }}</strong> إليك. شارك الرمز أدناه مع {{ OwnerName }} للموافقة على النقل — إدخاله يُتمّ عملية التسليم. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا كنت لا ترغب في أن تصبح مالك هذه المنظمة، فتجاهل هذا البريد ولا تشارك الرمز مع أي أحد. لن يطلبه منك فريق {{ Platform.Name }} أبدًا.</p>
</div>'),
    ('44000000-0000-0000-0005-000000000003', '43000000-0000-0000-0000-000000000005', N'tr', N'{{ OrganizationName }} sahiplik devri onay kodu',
N'<div class="header">
    <p class="eyebrow">Sahiplik devri</p>
    <h1>Sahiplik devrini onaylayın</h1>
</div>
<p class="message">Merhaba {{ TargetName }},</p>
<p class="message"><strong>{{ OwnerName }}</strong>, <strong>{{ OrganizationName }}</strong> organizasyonunun sahipliğini size devretmek istiyor. Devri onaylamak için aşağıdaki kodu {{ OwnerName }} ile paylaşın — kodun girilmesi devri tamamlar. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Bu organizasyonun sahibi olmak istemiyorsanız bu e-postayı yok sayın ve kodu kimseyle paylaşmayın. {{ Platform.Name }} bu kodu sizden hiçbir zaman istemez.</p>
</div>'),
    ('44000000-0000-0000-0005-000000000004', '43000000-0000-0000-0000-000000000005', N'fr', N'Code de confirmation du transfert de propriété de {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">Transfert de propriété</p>
    <h1>Confirmez le transfert de propriété</h1>
</div>
<p class="message">Bonjour {{ TargetName }},</p>
<p class="message"><strong>{{ OwnerName }}</strong> souhaite vous transférer la propriété de l''organisation <strong>{{ OrganizationName }}</strong>. Partagez le code ci-dessous avec {{ OwnerName }} pour approuver le transfert — sa saisie finalise la passation. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous ne souhaitez pas devenir propriétaire de cette organisation, ignorez cet e-mail et ne partagez le code avec personne. {{ Platform.Name }} ne vous le demandera jamais.</p>
</div>'),
    ('44000000-0000-0000-0005-000000000005', '43000000-0000-0000-0000-000000000005', N'zh', N'{{ OrganizationName }} 所有权转移确认码',
N'<div class="header">
    <p class="eyebrow">所有权转移</p>
    <h1>确认所有权转移</h1>
</div>
<p class="message">您好 {{ TargetName }}，</p>
<p class="message"><strong>{{ OwnerName }}</strong> 希望将组织 <strong>{{ OrganizationName }}</strong> 的所有权转移给您。请将以下确认码告知 {{ OwnerName }} 以批准此次转移 — 输入该码即可完成交接。确认码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果您不想成为该组织的所有者，请忽略此邮件，并且不要向任何人透露此码。{{ Platform.Name }} 绝不会向您索取。</p>
</div>'),
    ('44000000-0000-0000-0005-000000000006', '43000000-0000-0000-0000-000000000005', N'ur', N'{{ OrganizationName }} کی ملکیت کی منتقلی کا تصدیقی کوڈ',
N'<div class="header">
    <p class="eyebrow">ملکیت کی منتقلی</p>
    <h1>ملکیت کی منتقلی کی تصدیق کریں</h1>
</div>
<p class="message">السلام علیکم {{ TargetName }}،</p>
<p class="message"><strong>{{ OwnerName }}</strong> تنظیم <strong>{{ OrganizationName }}</strong> کی ملکیت آپ کو منتقل کرنا چاہتے ہیں۔ منتقلی کی منظوری کے لیے نیچے دیا گیا کوڈ {{ OwnerName }} کے ساتھ شیئر کریں — کوڈ درج ہونے پر منتقلی مکمل ہو جائے گی۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ اس تنظیم کے مالک نہیں بننا چاہتے تو اس ای میل کو نظر انداز کریں اور کوڈ کسی کے ساتھ شیئر نہ کریں۔ {{ Platform.Name }} کبھی آپ سے یہ کوڈ نہیں مانگے گا۔</p>
</div>'),
    ('44000000-0000-0000-0005-000000000007', '43000000-0000-0000-0000-000000000005', N'fa', N'کد تأیید انتقال مالکیت {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">انتقال مالکیت</p>
    <h1>انتقال مالکیت را تأیید کنید</h1>
</div>
<p class="message">سلام {{ TargetName }}،</p>
<p class="message"><strong>{{ OwnerName }}</strong> می‌خواهد مالکیت سازمان <strong>{{ OrganizationName }}</strong> را به شما منتقل کند. برای تأیید انتقال، کد زیر را با {{ OwnerName }} در میان بگذارید — با وارد شدن کد، انتقال کامل می‌شود. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر نمی‌خواهید مالک این سازمان شوید، این ایمیل را نادیده بگیرید و کد را با کسی به اشتراک نگذارید. {{ Platform.Name }} هرگز آن را از شما نمی‌خواهد.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000005'
    WHERE [Id] = '42000000-0000-0000-0000-000000000005';

    PRINT 'Created ownership-transfer-code template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'ownership-transfer-code template already exists';
END
GO

-- ============================================================
-- Template 5: ownership-transferred (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000006')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000006', '40000000-0000-0000-0000-000000000006', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000006', '42000000-0000-0000-0000-000000000006', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0006-000000000001', '43000000-0000-0000-0000-000000000006', N'en', N'Ownership of {{ OrganizationName }} has been transferred',
N'<div class="header">
    <p class="eyebrow">Ownership transfer</p>
    <h1>Ownership has been transferred</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Ownership of the organization <strong>{{ OrganizationName }}</strong> has been transferred from <strong>{{ PreviousOwnerName }}</strong> to <strong>{{ NewOwnerName }}</strong>. The previous owner''s membership now has administrator access.</p>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you did not expect this change, contact your administrator or {{ Platform.Name }} support immediately.</p>
</div>'),
    ('44000000-0000-0000-0006-000000000002', '43000000-0000-0000-0000-000000000006', N'ar', N'تم نقل ملكية {{ OrganizationName }}',
N'<div class="header">
    <p class="eyebrow">نقل الملكية</p>
    <h1>تم نقل الملكية</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">تم نقل ملكية منظمة <strong>{{ OrganizationName }}</strong> من <strong>{{ PreviousOwnerName }}</strong> إلى <strong>{{ NewOwnerName }}</strong>. أصبحت عضوية المالك السابق الآن بصلاحيات مشرف.</p>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا لم تكن تتوقع هذا التغيير، فتواصل فورًا مع مشرفك أو مع دعم {{ Platform.Name }}.</p>
</div>'),
    ('44000000-0000-0000-0006-000000000003', '43000000-0000-0000-0000-000000000006', N'tr', N'{{ OrganizationName }} sahipliği devredildi',
N'<div class="header">
    <p class="eyebrow">Sahiplik devri</p>
    <h1>Sahiplik devredildi</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message"><strong>{{ OrganizationName }}</strong> organizasyonunun sahipliği <strong>{{ PreviousOwnerName }}</strong> adlı kullanıcıdan <strong>{{ NewOwnerName }}</strong> adlı kullanıcıya devredildi. Önceki sahibin üyeliği artık yönetici erişimine sahiptir.</p>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Bu değişikliği beklemiyorsanız derhal yöneticinizle veya {{ Platform.Name }} destek ekibiyle iletişime geçin.</p>
</div>'),
    ('44000000-0000-0000-0006-000000000004', '43000000-0000-0000-0000-000000000006', N'fr', N'La propriété de {{ OrganizationName }} a été transférée',
N'<div class="header">
    <p class="eyebrow">Transfert de propriété</p>
    <h1>La propriété a été transférée</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">La propriété de l''organisation <strong>{{ OrganizationName }}</strong> a été transférée de <strong>{{ PreviousOwnerName }}</strong> à <strong>{{ NewOwnerName }}</strong>. L''ancien propriétaire dispose désormais d''un accès administrateur.</p>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''attendiez pas ce changement, contactez immédiatement votre administrateur ou l''assistance {{ Platform.Name }}.</p>
</div>'),
    ('44000000-0000-0000-0006-000000000005', '43000000-0000-0000-0000-000000000006', N'zh', N'{{ OrganizationName }} 的所有权已转移',
N'<div class="header">
    <p class="eyebrow">所有权转移</p>
    <h1>所有权已转移</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">组织 <strong>{{ OrganizationName }}</strong> 的所有权已从 <strong>{{ PreviousOwnerName }}</strong> 转移给 <strong>{{ NewOwnerName }}</strong>。前所有者的成员身份现为管理员权限。</p>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果您并未预期此变更，请立即联系您的管理员或 {{ Platform.Name }} 支持团队。</p>
</div>'),
    ('44000000-0000-0000-0006-000000000006', '43000000-0000-0000-0000-000000000006', N'ur', N'{{ OrganizationName }} کی ملکیت منتقل کر دی گئی',
N'<div class="header">
    <p class="eyebrow">ملکیت کی منتقلی</p>
    <h1>ملکیت منتقل کر دی گئی</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">تنظیم <strong>{{ OrganizationName }}</strong> کی ملکیت <strong>{{ PreviousOwnerName }}</strong> سے <strong>{{ NewOwnerName }}</strong> کو منتقل کر دی گئی ہے۔ سابقہ مالک کی رکنیت اب منتظم کی رسائی رکھتی ہے۔</p>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ کو اس تبدیلی کی توقع نہیں تھی تو فوری طور پر اپنے منتظم یا {{ Platform.Name }} سپورٹ سے رابطہ کریں۔</p>
</div>'),
    ('44000000-0000-0000-0006-000000000007', '43000000-0000-0000-0000-000000000006', N'fa', N'مالکیت {{ OrganizationName }} منتقل شد',
N'<div class="header">
    <p class="eyebrow">انتقال مالکیت</p>
    <h1>مالکیت منتقل شد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">مالکیت سازمان <strong>{{ OrganizationName }}</strong> از <strong>{{ PreviousOwnerName }}</strong> به <strong>{{ NewOwnerName }}</strong> منتقل شد. عضویت مالک قبلی اکنون دسترسی مدیر دارد.</p>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر انتظار این تغییر را نداشتید، بلافاصله با مدیر خود یا پشتیبانی {{ Platform.Name }} تماس بگیرید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000006'
    WHERE [Id] = '42000000-0000-0000-0000-000000000006';

    PRINT 'Created ownership-transferred template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'ownership-transferred template already exists';
END
GO

-- ============================================================
-- Template 7: account-deletion-requested (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000007')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000007', '40000000-0000-0000-0000-000000000007', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000007', '42000000-0000-0000-0000-000000000007', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0007-000000000001', '43000000-0000-0000-0000-000000000007', N'en', N'Your Account Deletion Has Been Scheduled',
N'<div class="header">
    <p class="eyebrow">Account deletion</p>
    <h1>Your account has been deactivated</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">We received a request to delete your account. It has been deactivated and signed out everywhere, and will be permanently deleted on <strong>{{ GraceEndsAt }}</strong> — {{ GraceDays }} days from now.</p>
<p class="message">Changed your mind? You can restore your account any time before that date.</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">Restore my account</a>
</div>
<p class="link-fallback">If the button does not work, copy and paste this link into your browser:</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you did not request this deletion, someone else may have access to your credentials. Restore your account now and change your password immediately.</p>
</div>'),
    ('44000000-0000-0000-0007-000000000002', '43000000-0000-0000-0000-000000000007', N'ar', N'تمت جدولة حذف حسابك',
N'<div class="header">
    <p class="eyebrow">حذف الحساب</p>
    <h1>تم تعطيل حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">لقد تلقينا طلبًا لحذف حسابك. تم تعطيل الحساب وتسجيل الخروج من جميع الأجهزة، وسيتم حذفه نهائيًا في <strong>{{ GraceEndsAt }}</strong> — أي بعد {{ GraceDays }} يومًا من الآن.</p>
<p class="message">هل غيرت رأيك؟ يمكنك استعادة حسابك في أي وقت قبل ذلك التاريخ.</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">استعادة حسابي</a>
</div>
<p class="link-fallback">إذا لم يعمل الزر، انسخ الرابط التالي والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا لم تطلب هذا الحذف، فقد يكون شخص آخر قد وصل إلى بيانات اعتمادك. استعد حسابك الآن وغيّر كلمة مرورك فورًا.</p>
</div>'),
    ('44000000-0000-0000-0007-000000000003', '43000000-0000-0000-0000-000000000007', N'tr', N'Hesabınızın Silinmesi Planlandı',
N'<div class="header">
    <p class="eyebrow">Hesap silme</p>
    <h1>Hesabınız devre dışı bırakıldı</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Hesabınızın silinmesi için bir talep aldık. Hesabınız devre dışı bırakıldı ve tüm cihazlardan çıkış yapıldı; <strong>{{ GraceEndsAt }}</strong> tarihinde — bugünden itibaren {{ GraceDays }} gün sonra — kalıcı olarak silinecektir.</p>
<p class="message">Fikriniz mi değişti? Bu tarihten önce hesabınızı istediğiniz zaman geri yükleyebilirsiniz.</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">Hesabımı geri yükle</a>
</div>
<p class="link-fallback">Düğme çalışmazsa şu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Bu silme talebini siz göndermediyseniz kimlik bilgilerinize başka biri erişmiş olabilir. Hesabınızı hemen geri yükleyin ve parolanızı derhal değiştirin.</p>
</div>'),
    ('44000000-0000-0000-0007-000000000004', '43000000-0000-0000-0000-000000000007', N'fr', N'La suppression de votre compte a été programmée',
N'<div class="header">
    <p class="eyebrow">Suppression du compte</p>
    <h1>Votre compte a été désactivé</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Nous avons reçu une demande de suppression de votre compte. Il a été désactivé et déconnecté de tous les appareils, et sera définitivement supprimé le <strong>{{ GraceEndsAt }}</strong>, soit dans {{ GraceDays }} jours.</p>
<p class="message">Vous avez changé d''avis ? Vous pouvez restaurer votre compte à tout moment avant cette date.</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">Restaurer mon compte</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez et collez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''avez pas demandé cette suppression, quelqu''un d''autre a peut-être accès à vos identifiants. Restaurez votre compte maintenant et changez immédiatement votre mot de passe.</p>
</div>'),
    ('44000000-0000-0000-0007-000000000005', '43000000-0000-0000-0000-000000000007', N'zh', N'您的账户删除已安排',
N'<div class="header">
    <p class="eyebrow">账户删除</p>
    <h1>您的账户已停用</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">我们收到了删除您账户的请求。账户已停用并在所有设备上退出登录，将于 <strong>{{ GraceEndsAt }}</strong>（{{ GraceDays }} 天后）被永久删除。</p>
<p class="message">改变主意了？在该日期之前，您可以随时恢复账户。</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">恢复我的账户</a>
</div>
<p class="link-fallback">如果按钮无法使用，请复制以下链接并粘贴到浏览器中：</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果这不是您本人发起的删除请求，您的凭据可能已被他人获取。请立即恢复账户并修改密码。</p>
</div>'),
    ('44000000-0000-0000-0007-000000000006', '43000000-0000-0000-0000-000000000007', N'ur', N'آپ کے اکاؤنٹ کو حذف کرنے کا عمل طے کر دیا گیا ہے',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کا حذف</p>
    <h1>آپ کا اکاؤنٹ غیر فعال کر دیا گیا ہے</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">ہمیں آپ کا اکاؤنٹ حذف کرنے کی درخواست موصول ہوئی ہے۔ اکاؤنٹ غیر فعال کر دیا گیا ہے اور تمام آلات سے سائن آؤٹ کر دیا گیا ہے، اور یہ <strong>{{ GraceEndsAt }}</strong> کو — آج سے {{ GraceDays }} دن بعد — مستقل طور پر حذف کر دیا جائے گا۔</p>
<p class="message">ارادہ بدل گیا؟ آپ اس تاریخ سے پہلے کسی بھی وقت اپنا اکاؤنٹ بحال کر سکتے ہیں۔</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">میرا اکاؤنٹ بحال کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کر کے اپنے براؤزر میں پیسٹ کریں:</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ نے یہ درخواست نہیں دی تو ممکن ہے کسی اور کو آپ کی لاگ اِن معلومات تک رسائی حاصل ہو۔ فوراً اپنا اکاؤنٹ بحال کریں اور اپنا پاس ورڈ تبدیل کریں۔</p>
</div>'),
    ('44000000-0000-0000-0007-000000000007', '43000000-0000-0000-0000-000000000007', N'fa', N'حذف حساب شما زمان‌بندی شد',
N'<div class="header">
    <p class="eyebrow">حذف حساب</p>
    <h1>حساب شما غیرفعال شد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">درخواستی برای حذف حساب شما دریافت کردیم. حساب غیرفعال و از همه دستگاه‌ها خارج شده است و در تاریخ <strong>{{ GraceEndsAt }}</strong> — یعنی {{ GraceDays }} روز دیگر — برای همیشه حذف خواهد شد.</p>
<p class="message">نظرتان عوض شد؟ تا پیش از آن تاریخ می‌توانید هر زمان حساب خود را بازیابی کنید.</p>
<div class="button-container">
    <a class="button" href="{{ RecoveryLink }}">بازیابی حساب من</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی و در مرورگر خود وارد کنید:</p>
<div class="link-box"><a href="{{ RecoveryLink }}">{{ RecoveryLink }}</a></div>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر شما این درخواست حذف را نداده‌اید، ممکن است شخص دیگری به اطلاعات ورود شما دسترسی داشته باشد. همین حالا حساب خود را بازیابی کنید و بلافاصله رمز عبور خود را تغییر دهید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000007'
    WHERE [Id] = '42000000-0000-0000-0000-000000000007';

    PRINT 'Created account-deletion-requested template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-deletion-requested template already exists';
END
GO

-- ============================================================
-- Template 8: account-deletion-verification (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000008')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000008', '40000000-0000-0000-0000-000000000008', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000008', '42000000-0000-0000-0000-000000000008', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0008-000000000001', '43000000-0000-0000-0000-000000000008', N'en', N'Confirm Your Account Deletion',
N'<div class="header">
    <p class="eyebrow">Account deletion</p>
    <h1>Confirm your deletion request</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Enter the code below to confirm the deletion of your account. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you did not request account deletion, do not enter this code anywhere and consider changing your password. Never share this code with anyone — {{ Platform.Name }} will never ask you for it.</p>
</div>'),
    ('44000000-0000-0000-0008-000000000002', '43000000-0000-0000-0000-000000000008', N'ar', N'تأكيد حذف حسابك',
N'<div class="header">
    <p class="eyebrow">حذف الحساب</p>
    <h1>تأكيد طلب الحذف</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">أدخل الرمز أدناه لتأكيد حذف حسابك. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا لم تطلب حذف الحساب، فلا تُدخل هذا الرمز في أي مكان وفكّر في تغيير كلمة مرورك. لا تشارك هذا الرمز مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا.</p>
</div>'),
    ('44000000-0000-0000-0008-000000000003', '43000000-0000-0000-0000-000000000008', N'tr', N'Hesap Silme İşlemini Onaylayın',
N'<div class="header">
    <p class="eyebrow">Hesap silme</p>
    <h1>Silme talebinizi onaylayın</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Hesabınızın silinmesini onaylamak için aşağıdaki kodu girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Hesap silme talebinde bulunmadıysanız bu kodu hiçbir yere girmeyin ve parolanızı değiştirmeyi düşünün. Bu kodu asla kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden hiçbir zaman istemez.</p>
</div>'),
    ('44000000-0000-0000-0008-000000000004', '43000000-0000-0000-0000-000000000008', N'fr', N'Confirmez la suppression de votre compte',
N'<div class="header">
    <p class="eyebrow">Suppression du compte</p>
    <h1>Confirmez votre demande de suppression</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Saisissez le code ci-dessous pour confirmer la suppression de votre compte. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''avez pas demandé la suppression de votre compte, ne saisissez ce code nulle part et envisagez de changer votre mot de passe. Ne partagez jamais ce code — {{ Platform.Name }} ne vous le demandera jamais.</p>
</div>'),
    ('44000000-0000-0000-0008-000000000005', '43000000-0000-0000-0000-000000000008', N'zh', N'确认删除您的账户',
N'<div class="header">
    <p class="eyebrow">账户删除</p>
    <h1>确认您的删除请求</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">请输入以下验证码以确认删除您的账户。验证码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果您并未请求删除账户，请勿在任何地方输入此验证码，并考虑修改密码。请勿与任何人分享此验证码 — {{ Platform.Name }} 绝不会向您索取。</p>
</div>'),
    ('44000000-0000-0000-0008-000000000006', '43000000-0000-0000-0000-000000000008', N'ur', N'اپنے اکاؤنٹ کے حذف کی تصدیق کریں',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کا حذف</p>
    <h1>اپنی حذف کرنے کی درخواست کی تصدیق کریں</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">اپنے اکاؤنٹ کے حذف کی تصدیق کے لیے نیچے دیا گیا کوڈ درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ نے اکاؤنٹ حذف کرنے کی درخواست نہیں دی تو یہ کوڈ کہیں بھی درج نہ کریں اور اپنا پاس ورڈ تبدیل کرنے پر غور کریں۔ یہ کوڈ کبھی کسی کے ساتھ شیئر نہ کریں — {{ Platform.Name }} کبھی آپ سے یہ کوڈ نہیں مانگے گا۔</p>
</div>'),
    ('44000000-0000-0000-0008-000000000007', '43000000-0000-0000-0000-000000000008', N'fa', N'حذف حساب خود را تأیید کنید',
N'<div class="header">
    <p class="eyebrow">حذف حساب</p>
    <h1>درخواست حذف خود را تأیید کنید</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">برای تأیید حذف حساب خود، کد زیر را وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر شما حذف حساب را درخواست نکرده‌اید، این کد را در هیچ جایی وارد نکنید و تغییر رمز عبور خود را در نظر بگیرید. این کد را هرگز با کسی به اشتراک نگذارید — {{ Platform.Name }} هرگز آن را از شما نمی‌خواهد.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000008'
    WHERE [Id] = '42000000-0000-0000-0000-000000000008';

    PRINT 'Created account-deletion-verification template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-deletion-verification template already exists';
END
GO

-- ============================================================
-- Template 9: account-deletion-cancelled (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000009')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000009', '40000000-0000-0000-0000-000000000009', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000009', '42000000-0000-0000-0000-000000000009', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0009-000000000001', '43000000-0000-0000-0000-000000000009', N'en', N'Your Account Has Been Restored',
N'<div class="header">
    <p class="eyebrow">Account deletion</p>
    <h1>Your account is back</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">The pending deletion of your account was cancelled on <strong>{{ CancelledAt }}</strong> and your account has been fully restored. Welcome back!</p>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you did not restore this account yourself, someone else may know your credentials — change your password immediately.</p>
</div>'),
    ('44000000-0000-0000-0009-000000000002', '43000000-0000-0000-0000-000000000009', N'ar', N'تمت استعادة حسابك',
N'<div class="header">
    <p class="eyebrow">حذف الحساب</p>
    <h1>عاد حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">تم إلغاء الحذف المعلق لحسابك في <strong>{{ CancelledAt }}</strong> وتمت استعادة حسابك بالكامل. مرحبًا بعودتك!</p>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إذا لم تكن أنت من استعاد هذا الحساب، فقد يعرف شخص آخر بيانات اعتمادك — غيّر كلمة مرورك فورًا.</p>
</div>'),
    ('44000000-0000-0000-0009-000000000003', '43000000-0000-0000-0000-000000000009', N'tr', N'Hesabınız Geri Yüklendi',
N'<div class="header">
    <p class="eyebrow">Hesap silme</p>
    <h1>Hesabınız geri döndü</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Hesabınızın bekleyen silme işlemi <strong>{{ CancelledAt }}</strong> tarihinde iptal edildi ve hesabınız tamamen geri yüklendi. Tekrar hoş geldiniz!</p>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Bu hesabı siz geri yüklemediyseniz kimlik bilgilerinizi başka biri biliyor olabilir — parolanızı derhal değiştirin.</p>
</div>'),
    ('44000000-0000-0000-0009-000000000004', '43000000-0000-0000-0000-000000000009', N'fr', N'Votre compte a été restauré',
N'<div class="header">
    <p class="eyebrow">Suppression du compte</p>
    <h1>Votre compte est de retour</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">La suppression en attente de votre compte a été annulée le <strong>{{ CancelledAt }}</strong> et votre compte a été entièrement restauré. Bon retour parmi nous !</p>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''avez pas restauré ce compte vous-même, quelqu''un d''autre connaît peut-être vos identifiants — changez immédiatement votre mot de passe.</p>
</div>'),
    ('44000000-0000-0000-0009-000000000005', '43000000-0000-0000-0000-000000000009', N'zh', N'您的账户已恢复',
N'<div class="header">
    <p class="eyebrow">账户删除</p>
    <h1>您的账户已恢复</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">您账户的待删除请求已于 <strong>{{ CancelledAt }}</strong> 取消，账户已完全恢复。欢迎回来！</p>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果不是您本人恢复了该账户，您的凭据可能已被他人知晓 — 请立即修改密码。</p>
</div>'),
    ('44000000-0000-0000-0009-000000000006', '43000000-0000-0000-0000-000000000009', N'ur', N'آپ کا اکاؤنٹ بحال کر دیا گیا ہے',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کا حذف</p>
    <h1>آپ کا اکاؤنٹ واپس آ گیا ہے</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">آپ کے اکاؤنٹ کا زیر التوا حذف <strong>{{ CancelledAt }}</strong> کو منسوخ کر دیا گیا اور آپ کا اکاؤنٹ مکمل طور پر بحال کر دیا گیا ہے۔ خوش آمدید!</p>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ نے خود یہ اکاؤنٹ بحال نہیں کیا تو ممکن ہے کسی اور کو آپ کی لاگ اِن معلومات معلوم ہوں — فوراً اپنا پاس ورڈ تبدیل کریں۔</p>
</div>'),
    ('44000000-0000-0000-0009-000000000007', '43000000-0000-0000-0000-000000000009', N'fa', N'حساب شما بازیابی شد',
N'<div class="header">
    <p class="eyebrow">حذف حساب</p>
    <h1>حساب شما برگشت</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">حذف در انتظارِ حساب شما در تاریخ <strong>{{ CancelledAt }}</strong> لغو شد و حساب شما به‌طور کامل بازیابی شده است. خوش برگشتید!</p>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر شما خودتان این حساب را بازیابی نکرده‌اید، ممکن است شخص دیگری اطلاعات ورود شما را بداند — بلافاصله رمز عبور خود را تغییر دهید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000009'
    WHERE [Id] = '42000000-0000-0000-0000-000000000009';

    PRINT 'Created account-deletion-cancelled template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-deletion-cancelled template already exists';
END
GO

-- ============================================================
-- Template 10: account-deletion-completed (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000010')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000010', '40000000-0000-0000-0000-000000000010', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000010', '42000000-0000-0000-0000-000000000010', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0010-000000000001', '43000000-0000-0000-0000-000000000010', N'en', N'Your Account Has Been Deleted',
N'<div class="header">
    <p class="eyebrow">Account deletion</p>
    <h1>Goodbye</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Your account and its personal data have been permanently deleted, as you requested. This address will receive no further messages from us.</p>
<div class="notice">
    <p class="notice-title">Please note</p>
    <p class="notice-text">For legal and security reasons, a minimal destruction record is retained in line with our retention policy: keyed one-way digests of your email and username, and nothing else. Thank you for having been with {{ Platform.Name }}.</p>
</div>'),
    ('44000000-0000-0000-0010-000000000002', '43000000-0000-0000-0000-000000000010', N'ar', N'تم حذف حسابك',
N'<div class="header">
    <p class="eyebrow">حذف الحساب</p>
    <h1>وداعًا</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">تم حذف حسابك وبياناتك الشخصية نهائيًا بناءً على طلبك. لن يتلقى هذا العنوان أي رسائل أخرى منا.</p>
<div class="notice">
    <p class="notice-title">يرجى الملاحظة</p>
    <p class="notice-text">لأسباب قانونية وأمنية، نحتفظ بحدّ أدنى من سجل الإتلاف وفقًا لسياسة الاحتفاظ لدينا: ملخّصات أحادية الاتجاه بمفتاح لبريدك واسم المستخدم، ولا شيء غير ذلك. شكرًا لأنك كنت معنا في {{ Platform.Name }}.</p>
</div>'),
    ('44000000-0000-0000-0010-000000000003', '43000000-0000-0000-0000-000000000010', N'tr', N'Hesabınız Silindi',
N'<div class="header">
    <p class="eyebrow">Hesap silme</p>
    <h1>Hoşça kalın</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Talebiniz üzerine hesabınız ve kişisel verileriniz kalıcı olarak silindi. Bu adres bizden başka mesaj almayacaktır.</p>
<div class="notice">
    <p class="notice-title">Lütfen dikkat</p>
    <p class="notice-text">Yasal ve güvenlik nedenleriyle, saklama politikamız doğrultusunda asgari düzeyde bir imha kaydı tutulur: e-postanızın ve kullanıcı adınızın anahtarlı tek yönlü özetleri, başka hiçbir şey değil. {{ Platform.Name }} ile olduğunuz için teşekkür ederiz.</p>
</div>'),
    ('44000000-0000-0000-0010-000000000004', '43000000-0000-0000-0000-000000000010', N'fr', N'Votre compte a été supprimé',
N'<div class="header">
    <p class="eyebrow">Suppression du compte</p>
    <h1>Au revoir</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Votre compte et ses données personnelles ont été définitivement supprimés, conformément à votre demande. Cette adresse ne recevra plus aucun message de notre part.</p>
<div class="notice">
    <p class="notice-title">À noter</p>
    <p class="notice-text">Pour des raisons légales et de sécurité, un enregistrement de destruction minimal est conservé conformément à notre politique de rétention : des condensats unidirectionnels à clé de votre e-mail et de votre nom d''utilisateur, rien de plus. Merci d''avoir fait partie de {{ Platform.Name }}.</p>
</div>'),
    ('44000000-0000-0000-0010-000000000005', '43000000-0000-0000-0000-000000000010', N'zh', N'您的账户已被删除',
N'<div class="header">
    <p class="eyebrow">账户删除</p>
    <h1>再见</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">应您的请求，您的账户及其个人数据已被永久删除。此地址将不会再收到我们的任何消息。</p>
<div class="notice">
    <p class="notice-title">请注意</p>
    <p class="notice-text">出于法律和安全原因，我们将按照保留政策保留最少量的销毁记录：您的邮箱和用户名的带密钥单向摘要，仅此而已。感谢您曾与 {{ Platform.Name }} 同行。</p>
</div>'),
    ('44000000-0000-0000-0010-000000000006', '43000000-0000-0000-0000-000000000010', N'ur', N'آپ کا اکاؤنٹ حذف کر دیا گیا ہے',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کا حذف</p>
    <h1>الوداع</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">آپ کی درخواست کے مطابق آپ کا اکاؤنٹ اور اس کا ذاتی ڈیٹا مستقل طور پر حذف کر دیا گیا ہے۔ اس پتے پر ہماری طرف سے مزید کوئی پیغام موصول نہیں ہوگا۔</p>
<div class="notice">
    <p class="notice-title">براہ کرم نوٹ کریں</p>
    <p class="notice-text">قانونی اور حفاظتی وجوہات کی بنا پر، ہماری برقراری پالیسی کے مطابق کم سے کم اتلاف کا ریکارڈ محفوظ رکھا جاتا ہے: آپ کے ای میل اور صارف نام کے کلید والے یک طرفہ ڈائجسٹ، اس کے سوا کچھ نہیں۔ {{ Platform.Name }} کے ساتھ رہنے کا شکریہ۔</p>
</div>'),
    ('44000000-0000-0000-0010-000000000007', '43000000-0000-0000-0000-000000000010', N'fa', N'حساب شما حذف شد',
N'<div class="header">
    <p class="eyebrow">حذف حساب</p>
    <h1>بدرود</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">بنا به درخواست شما، حساب و داده‌های شخصی آن برای همیشه حذف شد. این آدرس دیگر هیچ پیامی از ما دریافت نخواهد کرد.</p>
<div class="notice">
    <p class="notice-title">لطفاً توجه کنید</p>
    <p class="notice-text">به دلایل قانونی و امنیتی، حداقلی از سابقه امحا مطابق با سیاست نگهداری ما حفظ می‌شود: چکیده‌های یک‌طرفه با کلید از ایمیل و نام کاربری شما، و نه چیز دیگری. از این‌که با {{ Platform.Name }} بودید سپاسگزاریم.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000010'
    WHERE [Id] = '42000000-0000-0000-0000-000000000010';

    PRINT 'Created account-deletion-completed template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-deletion-completed template already exists';
END
GO

-- ============================================================
-- Template 11: privacy-policy-updated (global, Email channel)
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000011')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000011', '40000000-0000-0000-0000-000000000011', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000011', '42000000-0000-0000-0000-000000000011', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0011-000000000001', '43000000-0000-0000-0000-000000000011', N'en', N'Our Privacy Policy Is Changing',
N'<div class="header">
    <p class="eyebrow">Privacy policy</p>
    <h1>Our privacy policy is changing</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">We have updated our privacy policy to version <strong>{{ PolicyVersion }}</strong>, effective <strong>{{ EffectiveDate }}</strong>. Please review what changed — it explains what data we hold about you, how long we keep it, and how you can delete your account.</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">Read the updated policy</a>
</div>
<p class="link-fallback">If the button does not work, copy and paste this link into your browser:</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>'),
    ('44000000-0000-0000-0011-000000000002', '43000000-0000-0000-0000-000000000011', N'ar', N'سياسة الخصوصية لدينا تتغير',
N'<div class="header">
    <p class="eyebrow">سياسة الخصوصية</p>
    <h1>سياسة الخصوصية لدينا تتغير</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">لقد حدّثنا سياسة الخصوصية لدينا إلى الإصدار <strong>{{ PolicyVersion }}</strong>، وتسري اعتبارًا من <strong>{{ EffectiveDate }}</strong>. يرجى الاطلاع على ما تغيّر — فهي توضح ما نحتفظ به من بيانات عنك، ومدة الاحتفاظ بها، وكيف يمكنك حذف حسابك.</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">قراءة السياسة المحدّثة</a>
</div>
<p class="link-fallback">إذا لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>'),
    ('44000000-0000-0000-0011-000000000003', '43000000-0000-0000-0000-000000000011', N'tr', N'Gizlilik Politikamız Değişiyor',
N'<div class="header">
    <p class="eyebrow">Gizlilik politikası</p>
    <h1>Gizlilik politikamız değişiyor</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Gizlilik politikamızı <strong>{{ PolicyVersion }}</strong> sürümüne güncelledik; <strong>{{ EffectiveDate }}</strong> tarihinde yürürlüğe girecek. Lütfen nelerin değiştiğini inceleyin — politika, hakkınızda hangi verileri tuttuğumuzu, ne kadar süreyle sakladığımızı ve hesabınızı nasıl silebileceğinizi açıklar.</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">Güncellenen politikayı okuyun</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>'),
    ('44000000-0000-0000-0011-000000000004', '43000000-0000-0000-0000-000000000011', N'fr', N'Notre politique de confidentialité évolue',
N'<div class="header">
    <p class="eyebrow">Politique de confidentialité</p>
    <h1>Notre politique de confidentialité évolue</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Nous avons mis à jour notre politique de confidentialité vers la version <strong>{{ PolicyVersion }}</strong>, applicable à compter du <strong>{{ EffectiveDate }}</strong>. Veuillez consulter les changements — elle explique quelles données nous détenons à votre sujet, combien de temps nous les conservons et comment supprimer votre compte.</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">Lire la politique mise à jour</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez-collez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>'),
    ('44000000-0000-0000-0011-000000000005', '43000000-0000-0000-0000-000000000011', N'zh', N'我们的隐私政策即将变更',
N'<div class="header">
    <p class="eyebrow">隐私政策</p>
    <h1>我们的隐私政策即将变更</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">我们已将隐私政策更新至 <strong>{{ PolicyVersion }}</strong> 版，自 <strong>{{ EffectiveDate }}</strong> 起生效。请查看变更内容——它说明了我们持有您的哪些数据、保存多长时间，以及如何删除您的账户。</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">阅读更新后的政策</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制并粘贴到浏览器中：</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>'),
    ('44000000-0000-0000-0011-000000000006', '43000000-0000-0000-0000-000000000011', N'ur', N'ہماری رازداری کی پالیسی تبدیل ہو رہی ہے',
N'<div class="header">
    <p class="eyebrow">رازداری کی پالیسی</p>
    <h1>ہماری رازداری کی پالیسی تبدیل ہو رہی ہے</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">ہم نے اپنی رازداری کی پالیسی کو ورژن <strong>{{ PolicyVersion }}</strong> پر اپ ڈیٹ کر دیا ہے، جو <strong>{{ EffectiveDate }}</strong> سے نافذ ہو گی۔ براہِ کرم دیکھیں کہ کیا تبدیل ہوا — اس میں بتایا گیا ہے کہ ہم آپ کے بارے میں کون سا ڈیٹا رکھتے ہیں، کتنے عرصے رکھتے ہیں، اور آپ اپنا اکاؤنٹ کیسے حذف کر سکتے ہیں۔</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">اپ ڈیٹ شدہ پالیسی پڑھیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کر کے اپنے براؤزر میں چسپاں کریں:</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>'),
    ('44000000-0000-0000-0011-000000000007', '43000000-0000-0000-0000-000000000011', N'fa', N'سیاست حریم خصوصی ما در حال تغییر است',
N'<div class="header">
    <p class="eyebrow">سیاست حریم خصوصی</p>
    <h1>سیاست حریم خصوصی ما در حال تغییر است</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">ما سیاست حریم خصوصی خود را به نسخه <strong>{{ PolicyVersion }}</strong> به‌روزرسانی کرده‌ایم که از <strong>{{ EffectiveDate }}</strong> اجرا می‌شود. لطفاً تغییرات را بررسی کنید — این سند توضیح می‌دهد چه داده‌هایی از شما نگه می‌داریم، چه مدت نگه می‌داریم و چگونه می‌توانید حساب خود را حذف کنید.</p>
<div class="button-container">
    <a class="button" href="{{ PolicyLink }}">خواندن سیاست به‌روزشده</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود جای‌گذاری کنید:</p>
<div class="link-box"><a href="{{ PolicyLink }}">{{ PolicyLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000011'
    WHERE [Id] = '42000000-0000-0000-0000-000000000011';

    PRINT 'Created privacy-policy-updated template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'privacy-policy-updated template already exists';
END
GO

-- ============================================================
-- Template 12: new-device-sign-in (global, Email channel)
--
-- One action only, and it points at the ordinary password-reset page with no
-- token. There is deliberately no "this wasn't me" or "this was me" link:
-- mail scanners prefetch links, so a link that ended sessions would fire
-- before any human read the message.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000012')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000012', '40000000-0000-0000-0000-000000000012', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000012', '42000000-0000-0000-0000-000000000012', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0012-000000000001', '43000000-0000-0000-0000-000000000012', N'en', N'New sign-in from a new device',
N'<div class="header">
    <p class="eyebrow">Security alert</p>
    <h1>New sign-in to your account</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Your {{ Platform.Name }} account was just signed into from a device we have not seen before.</p>
<div class="notice">
    <p class="notice-title">Sign-in details</p>
    <p class="notice-text">Device: {{ DeviceName }}<br />IP address: {{ IpAddress }}<br />When: {{ SignedInAt }}</p>
</div>
<p class="message">If this was you, no action is needed.</p>
<p class="message">If it was not, change your password now. That signs out every device.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Change your password</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0012-000000000002', '43000000-0000-0000-0000-000000000012', N'ar', N'تسجيل دخول جديد من جهاز جديد',
N'<div class="header">
    <p class="eyebrow">تنبيه أمني</p>
    <h1>تسجيل دخول جديد إلى حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">تم تسجيل الدخول للتو إلى حسابك في {{ Platform.Name }} من جهاز لم نره من قبل.</p>
<div class="notice">
    <p class="notice-title">تفاصيل تسجيل الدخول</p>
    <p class="notice-text">الجهاز: {{ DeviceName }}<br />عنوان IP: {{ IpAddress }}<br />الوقت: {{ SignedInAt }}</p>
</div>
<p class="message">إن كان هذا أنت، فلا حاجة إلى أي إجراء.</p>
<p class="message">وإن لم يكن، فغيّر كلمة مرورك الآن؛ ذلك يُخرج كل الأجهزة من الحساب.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">تغيير كلمة المرور</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0012-000000000003', '43000000-0000-0000-0000-000000000012', N'tr', N'Yeni bir cihazdan oturum açıldı',
N'<div class="header">
    <p class="eyebrow">Güvenlik uyarısı</p>
    <h1>Hesabınızda yeni bir oturum açıldı</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{{ Platform.Name }} hesabınızda daha önce görmediğimiz bir cihazdan oturum açıldı.</p>
<div class="notice">
    <p class="notice-title">Oturum ayrıntıları</p>
    <p class="notice-text">Cihaz: {{ DeviceName }}<br />IP adresi: {{ IpAddress }}<br />Zaman: {{ SignedInAt }}</p>
</div>
<p class="message">Bu sizseniz yapmanız gereken bir şey yok.</p>
<p class="message">Siz değilseniz parolanızı hemen değiştirin. Bu, tüm cihazlardaki oturumları kapatır.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Parolanızı değiştirin</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0012-000000000004', '43000000-0000-0000-0000-000000000012', N'fr', N'Nouvelle connexion depuis un nouvel appareil',
N'<div class="header">
    <p class="eyebrow">Alerte de sécurité</p>
    <h1>Nouvelle connexion à votre compte</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Votre compte {{ Platform.Name }} vient d''être utilisé pour se connecter depuis un appareil que nous n''avions jamais vu.</p>
<div class="notice">
    <p class="notice-title">Détails de la connexion</p>
    <p class="notice-text">Appareil : {{ DeviceName }}<br />Adresse IP : {{ IpAddress }}<br />Date : {{ SignedInAt }}</p>
</div>
<p class="message">S''il s''agit de vous, aucune action n''est nécessaire.</p>
<p class="message">Sinon, changez votre mot de passe maintenant. Cela déconnecte tous les appareils.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Changer votre mot de passe</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0012-000000000005', '43000000-0000-0000-0000-000000000012', N'zh', N'检测到来自新设备的登录',
N'<div class="header">
    <p class="eyebrow">安全提醒</p>
    <h1>您的账户有新的登录</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">刚刚有人从我们未见过的设备登录了您的 {{ Platform.Name }} 账户。</p>
<div class="notice">
    <p class="notice-title">登录详情</p>
    <p class="notice-text">设备：{{ DeviceName }}<br />IP 地址：{{ IpAddress }}<br />时间：{{ SignedInAt }}</p>
</div>
<p class="message">如果是您本人，无需任何操作。</p>
<p class="message">如果不是，请立即修改密码。这会退出所有设备的登录。</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">修改密码</a>
</div>
<p class="link-fallback">如果按钮无法使用，请复制此链接到浏览器打开：</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0012-000000000006', '43000000-0000-0000-0000-000000000012', N'ur', N'نئے آلے سے نیا سائن اِن',
N'<div class="header">
    <p class="eyebrow">سیکیورٹی انتباہ</p>
    <h1>آپ کے اکاؤنٹ میں نیا سائن اِن</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">ابھی آپ کے {{ Platform.Name }} اکاؤنٹ میں ایسے آلے سے سائن اِن ہوا ہے جو ہم نے پہلے نہیں دیکھا۔</p>
<div class="notice">
    <p class="notice-title">سائن اِن کی تفصیلات</p>
    <p class="notice-text">آلہ: {{ DeviceName }}<br />آئی پی پتہ: {{ IpAddress }}<br />وقت: {{ SignedInAt }}</p>
</div>
<p class="message">اگر یہ آپ تھے تو کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر یہ آپ نہیں تھے تو ابھی اپنا پاس ورڈ تبدیل کریں۔ اس سے تمام آلات سے سائن آؤٹ ہو جائے گا۔</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">پاس ورڈ تبدیل کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کرکے اپنے براؤزر میں کھولیں:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0012-000000000007', '43000000-0000-0000-0000-000000000012', N'fa', N'ورود جدید از دستگاهی تازه',
N'<div class="header">
    <p class="eyebrow">هشدار امنیتی</p>
    <h1>ورود جدید به حساب شما</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">هم‌اکنون از دستگاهی که پیش‌تر ندیده بودیم به حساب {{ Platform.Name }} شما وارد شدند.</p>
<div class="notice">
    <p class="notice-title">جزئیات ورود</p>
    <p class="notice-text">دستگاه: {{ DeviceName }}<br />نشانی IP: {{ IpAddress }}<br />زمان: {{ SignedInAt }}</p>
</div>
<p class="message">اگر خودتان بوده‌اید، نیازی به هیچ کاری نیست.</p>
<p class="message">اگر نبوده‌اید، همین حالا گذرواژه‌تان را تغییر دهید؛ این کار همهٔ دستگاه‌ها را خارج می‌کند.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">تغییر گذرواژه</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود باز کنید:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000012'
    WHERE [Id] = '42000000-0000-0000-0000-000000000012';

    PRINT 'Created new-device-sign-in template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'new-device-sign-in template already exists';
END
GO

-- ============================================================
-- Template 13: account-deleted-by-admin (global, Email channel)
--
-- Separate from account-deletion-completed on purpose: that copy says "as you
-- requested", which is false when an administrator did it. Silence was the
-- previous behaviour and is the least defensible option at the moment personal
-- data is destroyed irreversibly.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000013')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000013', '40000000-0000-0000-0000-000000000013', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000013', '42000000-0000-0000-0000-000000000013', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0013-000000000001', '43000000-0000-0000-0000-000000000013', N'en', N'Your Account Has Been Deleted by an Administrator',
N'<div class="header">
    <p class="eyebrow">Account deletion</p>
    <h1>Your account was deleted</h1>
</div>
<p class="message">An administrator of {{ Platform.Name }} has permanently deleted your account and its personal data. This was not initiated by you, and it cannot be undone.</p>
<p class="message">This address will receive no further messages from us.</p>
<div class="notice">
    <p class="notice-title">Please note</p>
    <p class="notice-text">For legal and security reasons, a minimal destruction record is retained in line with our retention policy: keyed one-way digests of your email and username, and nothing else. If you believe this was a mistake, contact us using the privacy contact published in our privacy policy.</p>
</div>'),
    ('44000000-0000-0000-0013-000000000002', '43000000-0000-0000-0000-000000000013', N'ar', N'تم حذف حسابك من قِبَل أحد المسؤولين',
N'<div class="header">
    <p class="eyebrow">حذف الحساب</p>
    <h1>تم حذف حسابك</h1>
</div>
<p class="message">قام أحد مسؤولي {{ Platform.Name }} بحذف حسابك وبياناتك الشخصية نهائيًا. لم يصدر هذا الإجراء عنك، ولا يمكن التراجع عنه.</p>
<p class="message">لن يصلك أي بريد آخر منا على هذا العنوان.</p>
<div class="notice">
    <p class="notice-title">تنبيه</p>
    <p class="notice-text">لأسباب قانونية وأمنية، نحتفظ بحدّ أدنى من سجل الإتلاف وفقًا لسياسة الاحتفاظ لدينا: ملخّصات أحادية الاتجاه بمفتاح لبريدك واسم المستخدم، ولا شيء غير ذلك. وإن كنت ترى أن هذا خطأ، فتواصل معنا عبر جهة التواصل بشأن الخصوصية المنشورة في سياستنا.</p>
</div>'),
    ('44000000-0000-0000-0013-000000000003', '43000000-0000-0000-0000-000000000013', N'tr', N'Hesabınız bir yönetici tarafından silindi',
N'<div class="header">
    <p class="eyebrow">Hesap silme</p>
    <h1>Hesabınız silindi</h1>
</div>
<p class="message">{{ Platform.Name }} yöneticilerinden biri hesabınızı ve kişisel verilerinizi kalıcı olarak sildi. Bu işlem sizin tarafınızdan başlatılmadı ve geri alınamaz.</p>
<p class="message">Bu adrese bizden başka ileti gönderilmeyecek.</p>
<div class="notice">
    <p class="notice-title">Bilginize</p>
    <p class="notice-text">Yasal ve güvenlik nedenleriyle, saklama politikamız doğrultusunda asgari düzeyde bir imha kaydı tutulur: e-postanızın ve kullanıcı adınızın anahtarlı tek yönlü özetleri, başka hiçbir şey değil. Bunun bir hata olduğunu düşünüyorsanız, gizlilik politikamızda yayımlanan gizlilik iletişim adresinden bize ulaşın.</p>
</div>'),
    ('44000000-0000-0000-0013-000000000004', '43000000-0000-0000-0000-000000000013', N'fr', N'Votre compte a été supprimé par un administrateur',
N'<div class="header">
    <p class="eyebrow">Suppression de compte</p>
    <h1>Votre compte a été supprimé</h1>
</div>
<p class="message">Un administrateur de {{ Platform.Name }} a définitivement supprimé votre compte et vos données personnelles. Cette action n''a pas été engagée par vous et elle est irréversible.</p>
<p class="message">Cette adresse ne recevra plus aucun message de notre part.</p>
<div class="notice">
    <p class="notice-title">À noter</p>
    <p class="notice-text">Pour des raisons légales et de sécurité, un enregistrement de destruction minimal est conservé conformément à notre politique de rétention : des condensats unidirectionnels à clé de votre e-mail et de votre nom d''utilisateur, rien de plus. Si vous pensez qu''il s''agit d''une erreur, contactez-nous à l''adresse de contact confidentialité publiée dans notre politique.</p>
</div>'),
    ('44000000-0000-0000-0013-000000000005', '43000000-0000-0000-0000-000000000013', N'zh', N'您的账户已被管理员删除',
N'<div class="header">
    <p class="eyebrow">账户删除</p>
    <h1>您的账户已被删除</h1>
</div>
<p class="message">{{ Platform.Name }} 的管理员已永久删除您的账户及其个人数据。此操作并非由您发起，且无法撤销。</p>
<p class="message">此地址将不再收到我们的任何邮件。</p>
<div class="notice">
    <p class="notice-title">请注意</p>
    <p class="notice-text">出于法律和安全原因，我们将按照保留政策保留最少量的销毁记录：您的邮箱和用户名的带密钥单向摘要，仅此而已。如果您认为这是误操作，请通过我们隐私政策中公布的隐私联系方式与我们联系。</p>
</div>'),
    ('44000000-0000-0000-0013-000000000006', '43000000-0000-0000-0000-000000000013', N'ur', N'آپ کا اکاؤنٹ ایک منتظم کے ذریعے حذف کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کا حذف</p>
    <h1>آپ کا اکاؤنٹ حذف کر دیا گیا</h1>
</div>
<p class="message">{{ Platform.Name }} کے ایک منتظم نے آپ کا اکاؤنٹ اور آپ کا ذاتی ڈیٹا مستقل طور پر حذف کر دیا ہے۔ یہ عمل آپ کی جانب سے شروع نہیں کیا گیا اور اسے واپس نہیں لیا جا سکتا۔</p>
<p class="message">اس پتے پر ہماری جانب سے مزید کوئی پیغام نہیں آئے گا۔</p>
<div class="notice">
    <p class="notice-title">نوٹ</p>
    <p class="notice-text">قانونی اور حفاظتی وجوہات کی بنا پر، ہماری برقراری پالیسی کے مطابق کم سے کم اتلاف کا ریکارڈ محفوظ رکھا جاتا ہے: آپ کے ای میل اور صارف نام کے کلید والے یک طرفہ ڈائجسٹ، اس کے سوا کچھ نہیں۔ اگر آپ سمجھتے ہیں کہ یہ غلطی ہے تو ہماری پرائیویسی پالیسی میں شائع کردہ رازداری رابطہ پر ہم سے رجوع کریں۔</p>
</div>'),
    ('44000000-0000-0000-0013-000000000007', '43000000-0000-0000-0000-000000000013', N'fa', N'حساب شما توسط یکی از مدیران حذف شد',
N'<div class="header">
    <p class="eyebrow">حذف حساب</p>
    <h1>حساب شما حذف شد</h1>
</div>
<p class="message">یکی از مدیران {{ Platform.Name }} حساب شما و داده‌های شخصی‌تان را برای همیشه حذف کرد. این اقدام از سوی شما آغاز نشده و قابل بازگشت نیست.</p>
<p class="message">از این پس پیامی از ما به این نشانی ارسال نخواهد شد.</p>
<div class="notice">
    <p class="notice-title">توجه</p>
    <p class="notice-text">به دلایل قانونی و امنیتی، حداقلی از سابقه امحا مطابق با سیاست نگهداری ما حفظ می‌شود: چکیده‌های یک‌طرفه با کلید از ایمیل و نام کاربری شما، و نه چیز دیگری. اگر گمان می‌کنید این یک اشتباه است، از طریق نشانی تماس حریم خصوصی که در سیاست ما منتشر شده با ما تماس بگیرید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000013'
    WHERE [Id] = '42000000-0000-0000-0000-000000000013';

    PRINT 'Created account-deleted-by-admin template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-deleted-by-admin template already exists';
END
GO

-- ============================================================
-- Template 14: sessions-revoked-token-reuse (global, Email channel)
--
-- Sent at the one moment the account may already be under someone else's
-- control, so the only action offered is the ordinary password-reset page. A
-- link that restored a session would hand it straight to whoever triggered
-- this, and a tokenized one-click action would fire in a mail scanner's
-- prefetch before any human read the message.
--
-- The copy refuses to guess. Refresh-token reuse is a genuine theft signal AND
-- something an unlucky browser reload can produce, and the server cannot tell
-- the two apart - so the message says exactly that instead of announcing a
-- breach or promising there was none.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000014')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000014', '40000000-0000-0000-0000-000000000014', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000014', '42000000-0000-0000-0000-000000000014', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0014-000000000001', '43000000-0000-0000-0000-000000000014', N'en', N'You were signed out of every device',
N'<div class="header">
    <p class="eyebrow">Security alert</p>
    <h1>You were signed out of every device</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">One of the tokens that keeps you signed in to {{ Platform.Name }} was presented a second time. Those tokens are single-use, so we ended every session on your account rather than let a possibly-copied one keep working.</p>
<div class="notice">
    <p class="notice-title">What we saw</p>
    <p class="notice-text">Where from: {{ IpAddress }}<br />When: {{ DetectedAt }}</p>
</div>
<p class="message">This does not prove anyone attacked your account: a browser that loses its connection at the wrong moment produces the same signal. It can also mean someone else holds a copy of your token. We cannot tell which from here.</p>
<p class="message">If you are not certain it was you, change your password now. That is what makes a copied token worthless.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Change your password</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0014-000000000002', '43000000-0000-0000-0000-000000000014', N'ar', N'تم إخراجك من كل الأجهزة',
N'<div class="header">
    <p class="eyebrow">تنبيه أمني</p>
    <h1>تم إخراجك من كل الأجهزة</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">قُدِّم أحد الرموز التي تُبقيك مسجَّل الدخول إلى {{ Platform.Name }} مرةً ثانية. وهذه الرموز تُستعمل مرة واحدة فقط، فأنهينا كل الجلسات على حسابك بدلًا من أن نترك رمزًا يُحتمل أن تكون نسخة منه قد أُخذت يواصل العمل.</p>
<div class="notice">
    <p class="notice-title">ما الذي رصدناه</p>
    <p class="notice-text">من العنوان: {{ IpAddress }}<br />الوقت: {{ DetectedAt }}</p>
</div>
<p class="message">هذا لا يُثبت أن أحدًا هاجم حسابك؛ فمتصفح يفقد اتصاله في اللحظة غير المناسبة يُنتج الإشارة نفسها. وقد يعني كذلك أن نسخة من رمزك بحوزة شخص آخر. ولا سبيل لنا إلى التمييز بين الأمرين من هنا.</p>
<p class="message">إن لم تكن على يقين أن ذلك صدر عنك، فغيّر كلمة مرورك الآن؛ فهذا ما يجعل أي نسخة مأخوذة من الرمز بلا قيمة.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">تغيير كلمة المرور</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0014-000000000003', '43000000-0000-0000-0000-000000000014', N'tr', N'Tüm cihazlardaki oturumunuz kapatıldı',
N'<div class="header">
    <p class="eyebrow">Güvenlik uyarısı</p>
    <h1>Tüm cihazlardaki oturumunuz kapatıldı</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{{ Platform.Name }} hesabınızda oturumunuzu açık tutan belirteçlerden biri ikinci kez sunuldu. Bu belirteçler yalnızca bir kez kullanılabilir; kopyalanmış olabilecek bir belirtecin çalışmaya devam etmesine izin vermek yerine hesabınızdaki tüm oturumları sonlandırdık.</p>
<div class="notice">
    <p class="notice-title">Gördüklerimiz</p>
    <p class="notice-text">Nereden: {{ IpAddress }}<br />Ne zaman: {{ DetectedAt }}</p>
</div>
<p class="message">Bu, hesabınıza saldırıldığını kanıtlamaz: bağlantısını yanlış anda kaybeden bir tarayıcı da aynı sinyali üretir. Ancak belirtecinizin bir kopyasının başkasının elinde olduğu anlamına da gelebilir. Buradan hangisi olduğunu ayırt edemiyoruz.</p>
<p class="message">Bunun siz olduğunuzdan emin değilseniz parolanızı hemen değiştirin. Kopyalanmış bir belirteci değersiz kılan şey budur.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Parolanızı değiştirin</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0014-000000000004', '43000000-0000-0000-0000-000000000014', N'fr', N'Vous avez été déconnecté de tous vos appareils',
N'<div class="header">
    <p class="eyebrow">Alerte de sécurité</p>
    <h1>Vous avez été déconnecté de tous vos appareils</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">L''un des jetons qui vous maintiennent connecté à {{ Platform.Name }} a été présenté une seconde fois. Ces jetons sont à usage unique : nous avons donc mis fin à toutes les sessions de votre compte plutôt que de laisser fonctionner un jeton peut-être copié.</p>
<div class="notice">
    <p class="notice-title">Ce que nous avons observé</p>
    <p class="notice-text">Origine : {{ IpAddress }}<br />Date : {{ DetectedAt }}</p>
</div>
<p class="message">Cela ne prouve pas que votre compte a été attaqué : un navigateur qui perd sa connexion au mauvais moment produit exactement le même signal. Cela peut aussi vouloir dire qu''une copie de votre jeton se trouve entre d''autres mains. Nous ne pouvons pas trancher d''ici.</p>
<p class="message">Si vous n''êtes pas certain qu''il s''agissait de vous, changez votre mot de passe maintenant. C''est ce qui rend un jeton copié sans valeur.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Changer votre mot de passe</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0014-000000000005', '43000000-0000-0000-0000-000000000014', N'zh', N'您已从所有设备退出登录',
N'<div class="header">
    <p class="eyebrow">安全提醒</p>
    <h1>您已从所有设备退出登录</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">用于让您保持登录 {{ Platform.Name }} 的令牌之一被第二次使用。此类令牌只能使用一次，因此我们结束了您账户上的所有会话，而不是让一个可能已被复制的令牌继续有效。</p>
<div class="notice">
    <p class="notice-title">我们观察到的情况</p>
    <p class="notice-text">来源：{{ IpAddress }}<br />时间：{{ DetectedAt }}</p>
</div>
<p class="message">这并不能证明有人攻击了您的账户：浏览器在不恰当的时刻断开连接也会产生同样的信号。但它也可能意味着他人持有您令牌的副本。我们在此无法区分这两种情况。</p>
<p class="message">如果您不能确定这是您本人的操作，请立即修改密码。这正是让被复制的令牌失效的方法。</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">修改密码</a>
</div>
<p class="link-fallback">如果按钮无法使用，请复制此链接到浏览器打开：</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0014-000000000006', '43000000-0000-0000-0000-000000000014', N'ur', N'آپ کو تمام آلات سے سائن آؤٹ کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">سیکیورٹی انتباہ</p>
    <h1>آپ کو تمام آلات سے سائن آؤٹ کر دیا گیا</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{{ Platform.Name }} میں آپ کو سائن اِن رکھنے والے ٹوکنوں میں سے ایک دوسری بار پیش کیا گیا۔ یہ ٹوکن صرف ایک بار استعمال ہو سکتے ہیں، اس لیے ہم نے آپ کے اکاؤنٹ کے تمام سیشن ختم کر دیے، بجائے اس کے کہ ممکنہ طور پر نقل شدہ ٹوکن کام کرتا رہے۔</p>
<div class="notice">
    <p class="notice-title">ہم نے کیا دیکھا</p>
    <p class="notice-text">کہاں سے: {{ IpAddress }}<br />کب: {{ DetectedAt }}</p>
</div>
<p class="message">اس سے یہ ثابت نہیں ہوتا کہ کسی نے آپ کے اکاؤنٹ پر حملہ کیا ہے: غلط وقت پر رابطہ منقطع ہونے والا براؤزر بھی یہی اشارہ پیدا کرتا ہے۔ لیکن اس کا مطلب یہ بھی ہو سکتا ہے کہ آپ کے ٹوکن کی نقل کسی اور کے پاس ہے۔ ہم یہاں سے دونوں میں فرق نہیں کر سکتے۔</p>
<p class="message">اگر آپ کو یقین نہیں کہ یہ آپ تھے تو ابھی اپنا پاس ورڈ تبدیل کریں۔ یہی وہ چیز ہے جو نقل شدہ ٹوکن کو بےکار بنا دیتی ہے۔</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">پاس ورڈ تبدیل کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کرکے اپنے براؤزر میں کھولیں:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>'),
    ('44000000-0000-0000-0014-000000000007', '43000000-0000-0000-0000-000000000014', N'fa', N'از همهٔ دستگاه‌ها خارج شدید',
N'<div class="header">
    <p class="eyebrow">هشدار امنیتی</p>
    <h1>از همهٔ دستگاه‌ها خارج شدید</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">یکی از توکن‌هایی که شما را در {{ Platform.Name }} وارد نگه می‌دارد، بار دوم ارائه شد. این توکن‌ها فقط یک‌بار مصرف‌اند، بنابراین به‌جای آنکه بگذاریم توکنی که شاید از آن نسخه‌برداری شده باشد به کار خود ادامه دهد، همهٔ نشست‌های حساب شما را پایان دادیم.</p>
<div class="notice">
    <p class="notice-title">آنچه دیدیم</p>
    <p class="notice-text">از نشانی: {{ IpAddress }}<br />زمان: {{ DetectedAt }}</p>
</div>
<p class="message">این ثابت نمی‌کند کسی به حساب شما حمله کرده است: مرورگری که در لحظهٔ نامناسب اتصالش را از دست بدهد نیز همین نشانه را می‌سازد. اما می‌تواند به این معنا هم باشد که نسخه‌ای از توکن شما نزد شخص دیگری است. از اینجا نمی‌توانیم میان این دو تمایز بگذاریم.</p>
<p class="message">اگر مطمئن نیستید که خودتان بوده‌اید، همین حالا گذرواژه‌تان را تغییر دهید؛ همین کار است که نسخهٔ کپی‌شدهٔ توکن را بی‌ارزش می‌کند.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">تغییر گذرواژه</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود باز کنید:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000014'
    WHERE [Id] = '42000000-0000-0000-0000-000000000014';

    PRINT 'Created sessions-revoked-token-reuse template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'sessions-revoked-token-reuse template already exists';
END
GO

-- ============================================================
-- Template 15: session-limit-enforced (global, Email channel)
--
-- The copy's whole job is to remove alarm without removing attention. A device
-- that stops being signed in looks identical to a hijacking from the outside,
-- so the message names the cause in its first line - the account's own limit,
-- reached by the reader's own sign-in - and names the device that caused it.
--
-- Deliberately NOT written as a security alert: no red eyebrow, no "if this
-- wasn't you". Nothing suspicious happened, and copy that implies otherwise
-- teaches the reader to discount the alerts that do matter. The one line about
-- an unrecognised sign-in comes last and stays conditional in tone.
--
-- The button goes to the ordinary profile page, never a one-click action:
-- mail scanners prefetch links, so any link that ended a session would fire
-- before a human read the message.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000015')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000015', '40000000-0000-0000-0000-000000000015', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000015', '42000000-0000-0000-0000-000000000015', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0015-000000000001', '43000000-0000-0000-0000-000000000015', N'en', N'An older session was signed out',
N'<div class="header">
    <p class="eyebrow">Session activity</p>
    <h1>An older session was signed out</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">You just signed in on {{ NewDeviceName }}. Your {{ Platform.Name }} account is limited to {{ SessionLimit }} signed-in sessions at a time, so we ended the {{ EndedCount }} you had gone longest without using to make room.</p>
<div class="notice">
    <p class="notice-title">Signed out</p>
    <p class="notice-text">Devices: {{ EndedDevices }}<br />When: {{ SignedOutAt }}</p>
</div>
<p class="message">Nothing is wrong with your account, and you can sign back in on any of those devices whenever you like — doing so will simply retire whichever session is then the oldest.</p>
<p class="message">If you do not recognise the sign-in on {{ NewDeviceName }}, review your sessions and change your password.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">Review your sessions</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>'),
    ('44000000-0000-0000-0015-000000000002', '43000000-0000-0000-0000-000000000015', N'ar', N'أُنهيت جلسة أقدم على حسابك',
N'<div class="header">
    <p class="eyebrow">نشاط الجلسات</p>
    <h1>أُنهيت جلسة أقدم على حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">سجّلت دخولك للتوّ من {{ NewDeviceName }}. وحسابك على {{ Platform.Name }} محدود بـ {{ SessionLimit }} جلسة مفتوحة في الوقت نفسه، فأنهينا {{ EndedCount }} من الجلسات التي مضى على استعمالك لها أطول مدة لإفساح المجال.</p>
<div class="notice">
    <p class="notice-title">ما أُنهي</p>
    <p class="notice-text">الأجهزة: {{ EndedDevices }}<br />الوقت: {{ SignedOutAt }}</p>
</div>
<p class="message">لا خلل في حسابك، ويمكنك تسجيل الدخول من تلك الأجهزة متى شئت؛ وسيؤدي ذلك ببساطة إلى إنهاء الجلسة الأقدم حينها.</p>
<p class="message">وإن كنت لا تعرف تسجيل الدخول الذي جرى من {{ NewDeviceName }}، فراجع جلساتك وغيّر كلمة مرورك.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">مراجعة الجلسات</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>'),
    ('44000000-0000-0000-0015-000000000003', '43000000-0000-0000-0000-000000000015', N'tr', N'Daha eski bir oturum kapatıldı',
N'<div class="header">
    <p class="eyebrow">Oturum etkinliği</p>
    <h1>Daha eski bir oturum kapatıldı</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Az önce {{ NewDeviceName }} üzerinden oturum açtınız. {{ Platform.Name }} hesabınızda aynı anda en fazla {{ SessionLimit }} açık oturum bulunabilir; yer açmak için en uzun süredir kullanmadığınız {{ EndedCount }} oturumu sonlandırdık.</p>
<div class="notice">
    <p class="notice-title">Kapatılanlar</p>
    <p class="notice-text">Cihazlar: {{ EndedDevices }}<br />Ne zaman: {{ SignedOutAt }}</p>
</div>
<p class="message">Hesabınızda bir sorun yok; dilediğiniz zaman o cihazlarda yeniden oturum açabilirsiniz — bu yalnızca o an en eski olan oturumu sonlandırır.</p>
<p class="message">{{ NewDeviceName }} üzerindeki oturum açma işlemini tanımıyorsanız oturumlarınızı gözden geçirin ve parolanızı değiştirin.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">Oturumlarınızı inceleyin</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>'),
    ('44000000-0000-0000-0015-000000000004', '43000000-0000-0000-0000-000000000015', N'fr', N'Une session plus ancienne a été fermée',
N'<div class="header">
    <p class="eyebrow">Activité des sessions</p>
    <h1>Une session plus ancienne a été fermée</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Vous venez de vous connecter depuis {{ NewDeviceName }}. Votre compte {{ Platform.Name }} est limité à {{ SessionLimit }} sessions ouvertes simultanément : nous avons donc fermé les {{ EndedCount }} que vous n''aviez pas utilisées depuis le plus longtemps pour faire de la place.</p>
<div class="notice">
    <p class="notice-title">Sessions fermées</p>
    <p class="notice-text">Appareils : {{ EndedDevices }}<br />Date : {{ SignedOutAt }}</p>
</div>
<p class="message">Votre compte ne présente aucun problème et vous pouvez vous reconnecter sur ces appareils quand vous le souhaitez — cela mettra simplement fin à la session alors la plus ancienne.</p>
<p class="message">Si vous ne reconnaissez pas la connexion depuis {{ NewDeviceName }}, examinez vos sessions et changez votre mot de passe.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">Examiner vos sessions</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>'),
    ('44000000-0000-0000-0015-000000000005', '43000000-0000-0000-0000-000000000015', N'zh', N'一个较早的会话已退出登录',
N'<div class="header">
    <p class="eyebrow">会话动态</p>
    <h1>一个较早的会话已退出登录</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">您刚刚在 {{ NewDeviceName }} 上登录。您的 {{ Platform.Name }} 账户同时最多只能保持 {{ SessionLimit }} 个已登录会话，因此我们结束了您最久未使用的 {{ EndedCount }} 个会话以腾出位置。</p>
<div class="notice">
    <p class="notice-title">已退出登录</p>
    <p class="notice-text">设备：{{ EndedDevices }}<br />时间：{{ SignedOutAt }}</p>
</div>
<p class="message">您的账户一切正常，您随时可以在这些设备上重新登录——那样只会结束当时最早的那个会话。</p>
<p class="message">如果您不认识在 {{ NewDeviceName }} 上的这次登录，请查看您的会话并修改密码。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">查看您的会话</a>
</div>
<p class="link-fallback">如果按钮无法使用，请复制此链接到浏览器打开：</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>'),
    ('44000000-0000-0000-0015-000000000006', '43000000-0000-0000-0000-000000000015', N'ur', N'ایک پرانا سیشن سائن آؤٹ کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">سیشن سرگرمی</p>
    <h1>ایک پرانا سیشن سائن آؤٹ کر دیا گیا</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">آپ نے ابھی {{ NewDeviceName }} پر سائن اِن کیا۔ آپ کے {{ Platform.Name }} اکاؤنٹ پر بیک وقت زیادہ سے زیادہ {{ SessionLimit }} سیشن کھلے رہ سکتے ہیں، اس لیے جگہ بنانے کے واسطے ہم نے وہ {{ EndedCount }} سیشن ختم کر دیے جنہیں آپ نے سب سے زیادہ عرصے سے استعمال نہیں کیا تھا۔</p>
<div class="notice">
    <p class="notice-title">جو ختم ہوئے</p>
    <p class="notice-text">آلات: {{ EndedDevices }}<br />کب: {{ SignedOutAt }}</p>
</div>
<p class="message">آپ کے اکاؤنٹ میں کوئی خرابی نہیں، اور آپ جب چاہیں ان آلات پر دوبارہ سائن اِن کر سکتے ہیں — ایسا کرنے سے محض وہ سیشن ختم ہوگا جو اُس وقت سب سے پرانا ہوگا۔</p>
<p class="message">اگر آپ {{ NewDeviceName }} پر ہونے والے اس سائن اِن کو نہیں پہچانتے تو اپنے سیشن دیکھیں اور پاس ورڈ تبدیل کریں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">اپنے سیشن دیکھیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کرکے اپنے براؤزر میں کھولیں:</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>'),
    ('44000000-0000-0000-0015-000000000007', '43000000-0000-0000-0000-000000000015', N'fa', N'یک نشست قدیمی‌تر بسته شد',
N'<div class="header">
    <p class="eyebrow">فعالیت نشست‌ها</p>
    <h1>یک نشست قدیمی‌تر بسته شد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">هم‌اکنون از {{ NewDeviceName }} وارد شدید. حساب شما در {{ Platform.Name }} هم‌زمان تنها {{ SessionLimit }} نشست باز می‌پذیرد، بنابراین برای باز شدن جا، {{ EndedCount }} نشستی را که بیش از همه بی‌استفاده مانده بود پایان دادیم.</p>
<div class="notice">
    <p class="notice-title">آنچه بسته شد</p>
    <p class="notice-text">دستگاه‌ها: {{ EndedDevices }}<br />زمان: {{ SignedOutAt }}</p>
</div>
<p class="message">هیچ اشکالی در حساب شما نیست و هر وقت بخواهید می‌توانید دوباره روی همان دستگاه‌ها وارد شوید — این کار صرفاً نشستی را که آن‌گاه قدیمی‌ترین است پایان می‌دهد.</p>
<p class="message">اگر ورود انجام‌شده از {{ NewDeviceName }} را نمی‌شناسید، نشست‌هایتان را بررسی کنید و گذرواژه‌تان را تغییر دهید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSessionsLink }}">بررسی نشست‌ها</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود باز کنید:</p>
<div class="link-box"><a href="{{ ManageSessionsLink }}">{{ ManageSessionsLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000015'
    WHERE [Id] = '42000000-0000-0000-0000-000000000015';

    PRINT 'Created session-limit-enforced template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'session-limit-enforced template already exists';
END
GO

-- ============================================================
-- Template 16: secret-operation-challenge (global, Email channel)
--
-- Gates the operations that can break the platform outright: regenerating or
-- importing the signing key, the refresh-token HMAC key, or the gateway
-- token. The code is not the whole message - the reader is told which
-- operation was asked for, from where and when, because "someone is changing
-- a key" is only actionable if they can recognise a request they did not make.
--
-- The second notice names the blast radius instead of saying "this is
-- sensitive". By the time this email is read, an attacker who triggered it
-- already holds an administrator session, so the recipient's judgement is the
-- last control left standing - and judgement needs the consequences spelled
-- out, not a warning label.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000016')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000016', '40000000-0000-0000-0000-000000000016', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000016', '42000000-0000-0000-0000-000000000016', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0016-000000000001', '43000000-0000-0000-0000-000000000016', N'en', N'Confirm a change to this platform''s keys',
N'<div class="header">
    <p class="eyebrow">Platform security</p>
    <h1>Confirm a change to this platform''s keys</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Someone signed in to the {{ Platform.Name }} admin console as you and asked to change one of the cryptographic keys this platform runs on. Enter the code below to continue. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">What was requested</p>
    <p class="notice-text">Operation: {{ OperationCode }}<br />From: {{ IpAddress }}<br />When: {{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">Before you enter it</p>
    <p class="notice-text">Changing these keys can sign every user out, kill every password-reset link that has already been emailed, or take the API offline until it is reconfigured. If you did not request this, do not enter the code and do not share it: someone else is holding an administrator session on this platform. Sign out of every device and change your password.</p>
</div>'),
    ('44000000-0000-0000-0016-000000000002', '43000000-0000-0000-0000-000000000016', N'ar', N'تأكيد تغيير في مفاتيح هذه المنصة',
N'<div class="header">
    <p class="eyebrow">أمن المنصة</p>
    <h1>تأكيد تغيير في مفاتيح هذه المنصة</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">سجّل أحدهم الدخول إلى لوحة إدارة {{ Platform.Name }} باسمك، وطلب تغيير أحد مفاتيح التشفير التي تقوم عليها هذه المنصة. أدخل الرمز أدناه للمتابعة. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">ما الذي طُلِب</p>
    <p class="notice-text">العملية: {{ OperationCode }}<br />من العنوان: {{ IpAddress }}<br />الوقت: {{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">قبل أن تُدخِل الرمز</p>
    <p class="notice-text">قد يؤدي تغيير هذه المفاتيح إلى إخراج كل المستخدمين من حساباتهم، أو إبطال كل رابط لإعادة تعيين كلمة المرور سبق إرساله بالبريد، أو تعطيل واجهة البرمجة (API) إلى أن يُعاد ضبطها. وإن لم تكن أنت من طلب ذلك، فلا تُدخل الرمز ولا تشاركه مع أحد: فثمة شخص آخر يملك جلسة إدارية على هذه المنصة. سجّل الخروج من كل الأجهزة وغيّر كلمة مرورك.</p>
</div>'),
    ('44000000-0000-0000-0016-000000000003', '43000000-0000-0000-0000-000000000016', N'tr', N'Bu platformun anahtarlarında yapılacak değişikliği onaylayın',
N'<div class="header">
    <p class="eyebrow">Platform güvenliği</p>
    <h1>Bu platformun anahtarlarında yapılacak değişikliği onaylayın</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Biri, {{ Platform.Name }} yönetim konsoluna sizin adınıza giriş yaptı ve bu platformun üzerinde çalıştığı kriptografik anahtarlardan birini değiştirmeyi talep etti. Devam etmek için aşağıdaki kodu girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Ne talep edildi</p>
    <p class="notice-text">İşlem: {{ OperationCode }}<br />Nereden: {{ IpAddress }}<br />Ne zaman: {{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">Kodu girmeden önce</p>
    <p class="notice-text">Bu anahtarların değiştirilmesi tüm kullanıcıların oturumunu kapatabilir, daha önce e-postayla gönderilmiş her parola sıfırlama bağlantısını geçersiz kılabilir veya yeniden yapılandırılana kadar API''yi çevrimdışı bırakabilir. Bunu siz talep etmediyseniz kodu girmeyin ve kimseyle paylaşmayın: bu platformda başka biri açık bir yönetici oturumu tutuyor demektir. Tüm cihazlardaki oturumunuzu kapatın ve parolanızı değiştirin.</p>
</div>'),
    ('44000000-0000-0000-0016-000000000004', '43000000-0000-0000-0000-000000000016', N'fr', N'Confirmez une modification des clés de cette plateforme',
N'<div class="header">
    <p class="eyebrow">Sécurité de la plateforme</p>
    <h1>Confirmez une modification des clés de cette plateforme</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Quelqu''un s''est connecté à la console d''administration {{ Platform.Name }} en votre nom et a demandé à modifier l''une des clés cryptographiques sur lesquelles repose cette plateforme. Saisissez le code ci-dessous pour continuer. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Ce qui a été demandé</p>
    <p class="notice-text">Opération : {{ OperationCode }}<br />Origine : {{ IpAddress }}<br />Date : {{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">Avant de le saisir</p>
    <p class="notice-text">La modification de ces clés peut déconnecter tous les utilisateurs, invalider chaque lien de réinitialisation de mot de passe déjà envoyé par e-mail, ou rendre l''API indisponible jusqu''à sa reconfiguration. Si vous n''êtes pas à l''origine de cette demande, ne saisissez pas le code et ne le partagez pas : quelqu''un d''autre détient une session administrateur sur cette plateforme. Déconnectez-vous de tous vos appareils et changez votre mot de passe.</p>
</div>'),
    ('44000000-0000-0000-0016-000000000005', '43000000-0000-0000-0000-000000000016', N'zh', N'确认对本平台密钥的更改',
N'<div class="header">
    <p class="eyebrow">平台安全</p>
    <h1>确认对本平台密钥的更改</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">有人以您的身份登录了 {{ Platform.Name }} 管理控制台，并请求更改本平台所依赖的一项加密密钥。请输入以下验证码以继续。验证码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">所请求的内容</p>
    <p class="notice-text">操作：{{ OperationCode }}<br />来源：{{ IpAddress }}<br />时间：{{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">输入之前</p>
    <p class="notice-text">更改这些密钥可能会让所有用户退出登录、使已经发出的每一个密码重置链接失效，或导致 API 在重新配置之前无法使用。如果这并非您本人的请求，请不要输入此验证码，也不要将其透露给任何人：这说明有他人正持有本平台的管理员会话。请从所有设备退出登录，并修改您的密码。</p>
</div>'),
    ('44000000-0000-0000-0016-000000000006', '43000000-0000-0000-0000-000000000016', N'ur', N'اس پلیٹ فارم کی کلیدوں میں تبدیلی کی تصدیق کریں',
N'<div class="header">
    <p class="eyebrow">پلیٹ فارم کی سیکیورٹی</p>
    <h1>اس پلیٹ فارم کی کلیدوں میں تبدیلی کی تصدیق کریں</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">کسی نے آپ کی حیثیت سے {{ Platform.Name }} کے انتظامی کنسول میں سائن اِن کیا اور اُن خفیہ کاری کلیدوں میں سے ایک کو تبدیل کرنے کی درخواست دی جن پر یہ پلیٹ فارم چلتا ہے۔ جاری رکھنے کے لیے نیچے دیا گیا کوڈ درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">کیا درخواست کی گئی</p>
    <p class="notice-text">کارروائی: {{ OperationCode }}<br />کہاں سے: {{ IpAddress }}<br />کب: {{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">کوڈ درج کرنے سے پہلے</p>
    <p class="notice-text">ان کلیدوں کی تبدیلی ہر صارف کو سائن آؤٹ کر سکتی ہے، ای میل کیے جا چکے ہر پاس ورڈ ری سیٹ لنک کو بےکار کر سکتی ہے، یا API کو دوبارہ ترتیب دیے جانے تک بند کر سکتی ہے۔ اگر یہ درخواست آپ نے نہیں دی تو کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں: اس کا مطلب ہے کہ اس پلیٹ فارم پر کسی اور کے پاس منتظم کا سیشن کھلا ہوا ہے۔ تمام آلات سے سائن آؤٹ کریں اور اپنا پاس ورڈ تبدیل کریں۔</p>
</div>'),
    ('44000000-0000-0000-0016-000000000007', '43000000-0000-0000-0000-000000000016', N'fa', N'تغییر کلیدهای این پلتفرم را تأیید کنید',
N'<div class="header">
    <p class="eyebrow">امنیت پلتفرم</p>
    <h1>تغییر کلیدهای این پلتفرم را تأیید کنید</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">کسی با هویت شما وارد کنسول مدیریت {{ Platform.Name }} شده و درخواست کرده است یکی از کلیدهای رمزنگاری که این پلتفرم بر آن‌ها استوار است تغییر کند. برای ادامه، کد زیر را وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">آنچه درخواست شد</p>
    <p class="notice-text">عملیات: {{ OperationCode }}<br />از نشانی: {{ IpAddress }}<br />زمان: {{ RequestedAt }}</p>
</div>
<div class="notice">
    <p class="notice-title">پیش از وارد کردن کد</p>
    <p class="notice-text">تغییر این کلیدها می‌تواند همهٔ کاربران را از حسابشان خارج کند، هر پیوند بازنشانی گذرواژه را که پیش‌تر ایمیل شده است از کار بیندازد، یا API را تا زمان پیکربندی دوباره از دسترس خارج کند. اگر شما این درخواست را نداده‌اید، کد را وارد نکنید و آن را با کسی در میان نگذارید: یعنی شخص دیگری نشستی مدیریتی روی این پلتفرم در اختیار دارد. از همهٔ دستگاه‌ها خارج شوید و گذرواژه‌تان را تغییر دهید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000016'
    WHERE [Id] = '42000000-0000-0000-0000-000000000016';

    PRINT 'Created secret-operation-challenge template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'secret-operation-challenge template already exists';
END
GO

-- ============================================================
-- Template 17: password-created (global, Email channel)
--
-- Sent when an account that had NO password acquires one. The distinction from
-- template 18 is the whole reason this type exists: a rotation changes a secret
-- the owner already had, while this changes what the account can be opened
-- with. An external-only account was previously reachable only by whoever held
-- the Google or Apple account; now a typed password opens it too.
--
-- The link goes to the ordinary security page, never a tokenized one-click
-- undo: mail scanners prefetch links, so anything that revoked a credential
-- would fire before a human read the message.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000017')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000017', '40000000-0000-0000-0000-000000000017', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000017', '42000000-0000-0000-0000-000000000017', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0017-000000000001', '43000000-0000-0000-0000-000000000017', N'en', N'A password was added to your account',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>A password was added to your account</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Until now your {{ Platform.Name }} account had no password — you signed in through a connected account. A password has just been added, so from now on either way will sign you in.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">If that was you, there is nothing else to do.</p>
<p class="message">If it was not, someone else can now sign in with a password you did not choose. Change it immediately and review your security settings.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0017-000000000002', '43000000-0000-0000-0000-000000000017', N'ar', N'أُضيفت كلمة مرور إلى حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>أُضيفت كلمة مرور إلى حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">لم تكن لحسابك على {{ Platform.Name }} كلمة مرور حتى الآن، إذ كنت تدخل عبر حساب مرتبط. وقد أُضيفت كلمة مرور للتوّ، فصار بإمكانك الدخول بأي من الطريقتين.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">إن كنت أنت من فعل ذلك، فلا حاجة إلى أي إجراء.</p>
<p class="message">وإن لم تكن أنت، فبإمكان شخص آخر الآن الدخول بكلمة مرور لم تخترها. غيّرها فورًا وراجع إعدادات الأمان.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0017-000000000003', '43000000-0000-0000-0000-000000000017', N'tr', N'Hesabınıza bir parola eklendi',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Hesabınıza bir parola eklendi</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{{ Platform.Name }} hesabınızın şimdiye kadar parolası yoktu; bağlı bir hesapla giriş yapıyordunuz. Az önce bir parola eklendi, artık iki yöntemle de giriş yapabilirsiniz.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">Bunu siz yaptıysanız yapmanız gereken başka bir şey yok.</p>
<p class="message">Siz yapmadıysanız, artık bir başkası sizin seçmediğiniz bir parolayla giriş yapabilir. Parolayı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0017-000000000004', '43000000-0000-0000-0000-000000000017', N'fr', N'Un mot de passe a été ajouté à votre compte',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Un mot de passe a été ajouté à votre compte</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Jusqu''ici, votre compte {{ Platform.Name }} n''avait pas de mot de passe : vous vous connectiez avec un compte associé. Un mot de passe vient d''être ajouté ; désormais, les deux méthodes vous connectent.</p>
<div class="notice">
    <p class="notice-title">Quand</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">Si c''était vous, il n''y a rien d''autre à faire.</p>
<p class="message">Sinon, quelqu''un peut désormais se connecter avec un mot de passe que vous n''avez pas choisi. Changez-le immédiatement et vérifiez vos paramètres de sécurité.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0017-000000000005', '43000000-0000-0000-0000-000000000017', N'zh', N'您的账户已添加密码',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>您的账户已添加密码</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">此前您的 {{ Platform.Name }} 账户没有密码，您一直通过关联账户登录。刚刚已为账户添加密码，今后两种方式都可以登录。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">如果这是您本人操作，无需其他处理。</p>
<p class="message">如果不是，他人现在可以用您未设置的密码登录。请立即修改密码并检查安全设置。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0017-000000000006', '43000000-0000-0000-0000-000000000017', N'ur', N'آپ کے اکاؤنٹ میں پاس ورڈ شامل کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>آپ کے اکاؤنٹ میں پاس ورڈ شامل کر دیا گیا</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">اب تک آپ کے {{ Platform.Name }} اکاؤنٹ کا کوئی پاس ورڈ نہیں تھا؛ آپ منسلک اکاؤنٹ سے سائن اِن کرتے تھے۔ ابھی ایک پاس ورڈ شامل کیا گیا ہے، اس لیے اب دونوں طریقوں سے سائن اِن ہو سکے گا۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">اگر یہ آپ نے کیا ہے تو مزید کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر آپ نے نہیں کیا تو اب کوئی اور ایسے پاس ورڈ سے سائن اِن کر سکتا ہے جو آپ نے منتخب نہیں کیا۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0017-000000000007', '43000000-0000-0000-0000-000000000017', N'fa', N'رمز عبوری به حساب شما افزوده شد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>رمز عبوری به حساب شما افزوده شد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">تا کنون حساب شما در {{ Platform.Name }} رمز عبوری نداشت و با یک حساب متصل وارد می‌شدید. هم‌اکنون رمز عبوری افزوده شد، بنابراین از این پس هر دو روش شما را وارد می‌کند.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
<p class="message">اگر این کار را شما انجام داده‌اید، اقدام دیگری لازم نیست.</p>
<p class="message">اگر شما نبوده‌اید، اکنون شخص دیگری می‌تواند با رمزی که شما انتخاب نکرده‌اید وارد شود. بی‌درنگ آن را تغییر دهید و تنظیمات امنیتی را بررسی کنید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000017'
    WHERE [Id] = '42000000-0000-0000-0000-000000000017';

    PRINT 'Created password-created template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'password-created template already exists';
END
GO

-- ============================================================
-- Template 17, version 2: password-created, with the passkeys that stay (S20)
--
-- A password set by the reset link revokes every passkey registered in the 72 hours
-- before it (D-T19 D), as the reset of an existing password does; the older ones stay.
-- Version 2 lists them, as template 18's version 2 does (REVIEW 150 F12), with when each
-- was added and last used, so the owner can spot one they do not recognise. The block
-- shows only when the account has one (PasskeyCount > 0); each name is the owner's own
-- text and is encoded like every value. Every other word is version 1's.
--
-- Published only while the seeded version 1 is the published one, under the next free
-- version number, as for template 18's version 2.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000017')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0002-000000000017')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0002-000000000017', '42000000-0000-0000-0000-000000000017',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'Lists the passkeys that stay (S20)', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000017';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0002-0017-000000000001', '43000000-0000-0000-0002-000000000017', N'en', N'A password was added to your account',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>A password was added to your account</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Until now your {{ Platform.Name }} account had no password — you signed in through a connected account. A password has just been added, so from now on either way will sign you in.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">Passkeys on your account</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: added {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}last used {{ passkey.LastUsedAt }}{% else %}never used{% endif %}<br />{% endfor %}If you do not recognise one, remove it in your security settings.</p>
</div>{% endif %}
<p class="message">If that was you, there is nothing else to do.</p>
<p class="message">If it was not, someone else can now sign in with a password you did not choose. Change it immediately and review your security settings.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0017-000000000002', '43000000-0000-0000-0002-000000000017', N'ar', N'أُضيفت كلمة مرور إلى حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>أُضيفت كلمة مرور إلى حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">لم تكن لحسابك على {{ Platform.Name }} كلمة مرور حتى الآن، إذ كنت تدخل عبر حساب مرتبط. وقد أُضيفت كلمة مرور للتوّ، فصار بإمكانك الدخول بأي من الطريقتين.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">مفاتيح المرور في حسابك</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: أُضيف {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}آخر استخدام {{ passkey.LastUsedAt }}{% else %}لم يُستخدم بعد{% endif %}<br />{% endfor %}إن لم تعرف واحدًا منها فاحذفه من إعدادات الأمان.</p>
</div>{% endif %}
<p class="message">إن كنت أنت من فعل ذلك، فلا حاجة إلى أي إجراء.</p>
<p class="message">وإن لم تكن أنت، فبإمكان شخص آخر الآن الدخول بكلمة مرور لم تخترها. غيّرها فورًا وراجع إعدادات الأمان.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0017-000000000003', '43000000-0000-0000-0002-000000000017', N'tr', N'Hesabınıza bir parola eklendi',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Hesabınıza bir parola eklendi</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{{ Platform.Name }} hesabınızın şimdiye kadar parolası yoktu; bağlı bir hesapla giriş yapıyordunuz. Az önce bir parola eklendi, artık iki yöntemle de giriş yapabilirsiniz.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">Hesabınızdaki geçiş anahtarları</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: eklendi {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}son kullanım {{ passkey.LastUsedAt }}{% else %}hiç kullanılmadı{% endif %}<br />{% endfor %}Tanımadığınız biri varsa güvenlik ayarlarınızdan kaldırın.</p>
</div>{% endif %}
<p class="message">Bunu siz yaptıysanız yapmanız gereken başka bir şey yok.</p>
<p class="message">Siz yapmadıysanız, artık bir başkası sizin seçmediğiniz bir parolayla giriş yapabilir. Parolayı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0017-000000000004', '43000000-0000-0000-0002-000000000017', N'fr', N'Un mot de passe a été ajouté à votre compte',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Un mot de passe a été ajouté à votre compte</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Jusqu''ici, votre compte {{ Platform.Name }} n''avait pas de mot de passe : vous vous connectiez avec un compte associé. Un mot de passe vient d''être ajouté ; désormais, les deux méthodes vous connectent.</p>
<div class="notice">
    <p class="notice-title">Quand</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">Les clés d''accès de votre compte</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: ajoutée le {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}dernière utilisation {{ passkey.LastUsedAt }}{% else %}jamais utilisée{% endif %}<br />{% endfor %}Si vous n''en reconnaissez pas une, supprimez-la dans vos paramètres de sécurité.</p>
</div>{% endif %}
<p class="message">Si c''était vous, il n''y a rien d''autre à faire.</p>
<p class="message">Sinon, quelqu''un peut désormais se connecter avec un mot de passe que vous n''avez pas choisi. Changez-le immédiatement et vérifiez vos paramètres de sécurité.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0017-000000000005', '43000000-0000-0000-0002-000000000017', N'zh', N'您的账户已添加密码',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>您的账户已添加密码</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">此前您的 {{ Platform.Name }} 账户没有密码，您一直通过关联账户登录。刚刚已为账户添加密码，今后两种方式都可以登录。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">您账户中的通行密钥</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: 添加于 {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}上次使用 {{ passkey.LastUsedAt }}{% else %}从未使用{% endif %}<br />{% endfor %}如有您不认识的，请在安全设置中将其删除。</p>
</div>{% endif %}
<p class="message">如果这是您本人操作，无需其他处理。</p>
<p class="message">如果不是，他人现在可以用您未设置的密码登录。请立即修改密码并检查安全设置。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0017-000000000006', '43000000-0000-0000-0002-000000000017', N'ur', N'آپ کے اکاؤنٹ میں پاس ورڈ شامل کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>آپ کے اکاؤنٹ میں پاس ورڈ شامل کر دیا گیا</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">اب تک آپ کے {{ Platform.Name }} اکاؤنٹ کا کوئی پاس ورڈ نہیں تھا؛ آپ منسلک اکاؤنٹ سے سائن اِن کرتے تھے۔ ابھی ایک پاس ورڈ شامل کیا گیا ہے، اس لیے اب دونوں طریقوں سے سائن اِن ہو سکے گا۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">آپ کے اکاؤنٹ کی پاس کیز</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: شامل کی گئی {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}آخری استعمال {{ passkey.LastUsedAt }}{% else %}کبھی استعمال نہیں ہوئی{% endif %}<br />{% endfor %}اگر آپ ان میں سے کسی کو نہیں پہچانتے تو اسے حفاظتی ترتیبات سے ہٹا دیں۔</p>
</div>{% endif %}
<p class="message">اگر یہ آپ نے کیا ہے تو مزید کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر آپ نے نہیں کیا تو اب کوئی اور ایسے پاس ورڈ سے سائن اِن کر سکتا ہے جو آپ نے منتخب نہیں کیا۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0017-000000000007', '43000000-0000-0000-0002-000000000017', N'fa', N'رمز عبوری به حساب شما افزوده شد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>رمز عبوری به حساب شما افزوده شد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">تا کنون حساب شما در {{ Platform.Name }} رمز عبوری نداشت و با یک حساب متصل وارد می‌شدید. هم‌اکنون رمز عبوری افزوده شد، بنابراین از این پس هر دو روش شما را وارد می‌کند.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ SetAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">کلیدهای عبور حساب شما</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: افزوده شده در {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}آخرین استفاده {{ passkey.LastUsedAt }}{% else %}هرگز استفاده نشده{% endif %}<br />{% endfor %}اگر یکی را نمی‌شناسید، آن را از تنظیمات امنیتی حذف کنید.</p>
</div>{% endif %}
<p class="message">اگر این کار را شما انجام داده‌اید، اقدام دیگری لازم نیست.</p>
<p class="message">اگر شما نبوده‌اید، اکنون شخص دیگری می‌تواند با رمزی که شما انتخاب نکرده‌اید وارد شود. بی‌درنگ آن را تغییر دهید و تنظیمات امنیتی را بررسی کنید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0002-000000000017'
    WHERE [Id] = '42000000-0000-0000-0000-000000000017'
      AND [PublishedVersionId] = '43000000-0000-0000-0000-000000000017';

    PRINT 'Created password-created template version 2 (7 translations)';
END
ELSE
BEGIN
    PRINT 'password-created template version 2 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 18: password-changed (global, Email channel)
--
-- Sent whenever an existing password is replaced, from the profile screen or
-- through a reset link. The copy deliberately does not name which route was
-- used: the aggregate cannot tell them apart, and a message that guessed wrong
-- would teach the reader to distrust the accurate parts too.
--
-- Session termination is described conditionally because it is configurable
-- (Session:TerminateSessionsOnPasswordChange / …OnPasswordReset). Promising a
-- sign-out that did not happen is worse than describing the possibility.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000018')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000018', '40000000-0000-0000-0000-000000000018', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000018', '42000000-0000-0000-0000-000000000018', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0018-000000000001', '43000000-0000-0000-0000-000000000018', N'en', N'Your password was changed',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Your password was changed</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">The password on your {{ Platform.Name }} account was just changed. Depending on your settings, this may also have signed you out on your other devices.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">If that was you, there is nothing else to do.</p>
<p class="message">If it was not, whoever made the change can sign in as you right now. Change your password immediately and review your security settings.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0018-000000000002', '43000000-0000-0000-0000-000000000018', N'ar', N'تم تغيير كلمة مرور حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>تم تغيير كلمة مرور حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">غُيّرت للتوّ كلمة مرور حسابك على {{ Platform.Name }}. وقد يكون ذلك أنهى جلساتك على أجهزتك الأخرى، بحسب الإعدادات.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">إن كنت أنت من غيّرها، فلا حاجة إلى أي إجراء.</p>
<p class="message">وإن لم تكن أنت، فمن أجرى التغيير يستطيع الدخول باسمك الآن. غيّر كلمة المرور فورًا وراجع إعدادات الأمان.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0018-000000000003', '43000000-0000-0000-0000-000000000018', N'tr', N'Parolanız değiştirildi',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Parolanız değiştirildi</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{{ Platform.Name }} hesabınızın parolası az önce değiştirildi. Ayarlarınıza bağlı olarak bu, diğer cihazlarınızdaki oturumlarınızı da kapatmış olabilir.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">Bunu siz yaptıysanız yapmanız gereken başka bir şey yok.</p>
<p class="message">Siz yapmadıysanız, değişikliği yapan kişi şu anda sizin adınıza giriş yapabilir. Parolanızı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0018-000000000004', '43000000-0000-0000-0000-000000000018', N'fr', N'Votre mot de passe a été modifié',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Votre mot de passe a été modifié</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Le mot de passe de votre compte {{ Platform.Name }} vient d''être modifié. Selon vos paramètres, cela peut aussi vous avoir déconnecté sur vos autres appareils.</p>
<div class="notice">
    <p class="notice-title">Quand</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">Si c''était vous, il n''y a rien d''autre à faire.</p>
<p class="message">Sinon, la personne qui a fait ce changement peut se connecter à votre place dès maintenant. Changez votre mot de passe immédiatement et vérifiez vos paramètres de sécurité.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0018-000000000005', '43000000-0000-0000-0000-000000000018', N'zh', N'您的密码已修改',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>您的密码已修改</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">您的 {{ Platform.Name }} 账户密码刚刚被修改。视您的设置而定，这可能同时让您在其他设备上退出了登录。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">如果这是您本人操作，无需其他处理。</p>
<p class="message">如果不是，进行此修改的人现在就能以您的身份登录。请立即修改密码并检查安全设置。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0018-000000000006', '43000000-0000-0000-0000-000000000018', N'ur', N'آپ کا پاس ورڈ تبدیل کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>آپ کا پاس ورڈ تبدیل کر دیا گیا</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">آپ کے {{ Platform.Name }} اکاؤنٹ کا پاس ورڈ ابھی تبدیل کیا گیا ہے۔ آپ کی ترتیبات کے مطابق ممکن ہے اس سے آپ کے دوسرے آلات پر بھی سائن آؤٹ ہو گیا ہو۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">اگر یہ آپ نے کیا ہے تو مزید کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر آپ نے نہیں کیا تو جس نے یہ تبدیلی کی ہے وہ ابھی آپ کی حیثیت سے سائن اِن کر سکتا ہے۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0018-000000000007', '43000000-0000-0000-0000-000000000018', N'fa', N'رمز عبور شما تغییر کرد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>رمز عبور شما تغییر کرد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">رمز عبور حساب شما در {{ Platform.Name }} هم‌اکنون تغییر کرد. بسته به تنظیمات شما، ممکن است این کار شما را روی دستگاه‌های دیگرتان نیز خارج کرده باشد.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
<p class="message">اگر این کار را شما انجام داده‌اید، اقدام دیگری لازم نیست.</p>
<p class="message">اگر شما نبوده‌اید، هر کس این تغییر را انجام داده هم‌اکنون می‌تواند به جای شما وارد شود. بی‌درنگ رمز عبور را تغییر دهید و تنظیمات امنیتی را بررسی کنید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000018'
    WHERE [Id] = '42000000-0000-0000-0000-000000000018';

    PRINT 'Created password-changed template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'password-changed template already exists';
END
GO

-- ============================================================
-- Template 18, version 2: password-changed, with the passkeys that stay (S20)
--
-- A password reset, a password change and an administrator's lock revoke every passkey
-- registered in the 72 hours before them (D-T19 D); the older ones stay. Version 2 lists
-- those that stay, with when each was added and last used (P7-R12), so the owner can spot
-- one they do not recognise. The block shows only when the account has one
-- (PasskeyCount > 0); each name is the owner's own text and is encoded like every value.
-- Every other word is version 1's.
--
-- Published only while the seeded version 1 is the published one, under the next free
-- version number, as for template 21's later versions.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000018')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0002-000000000018')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0002-000000000018', '42000000-0000-0000-0000-000000000018',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'Lists the passkeys that stay (S20)', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000018';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0002-0018-000000000001', '43000000-0000-0000-0002-000000000018', N'en', N'Your password was changed',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Your password was changed</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">The password on your {{ Platform.Name }} account was just changed. Depending on your settings, this may also have signed you out on your other devices.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">Passkeys on your account</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: added {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}last used {{ passkey.LastUsedAt }}{% else %}never used{% endif %}<br />{% endfor %}If you do not recognise one, remove it in your security settings.</p>
</div>{% endif %}
<p class="message">If that was you, there is nothing else to do.</p>
<p class="message">If it was not, whoever made the change can sign in as you right now. Change your password immediately and review your security settings.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0018-000000000002', '43000000-0000-0000-0002-000000000018', N'ar', N'تم تغيير كلمة مرور حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>تم تغيير كلمة مرور حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">غُيّرت للتوّ كلمة مرور حسابك على {{ Platform.Name }}. وقد يكون ذلك أنهى جلساتك على أجهزتك الأخرى، بحسب الإعدادات.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">مفاتيح المرور في حسابك</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: أُضيف {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}آخر استخدام {{ passkey.LastUsedAt }}{% else %}لم يُستخدم بعد{% endif %}<br />{% endfor %}إن لم تعرف واحدًا منها فاحذفه من إعدادات الأمان.</p>
</div>{% endif %}
<p class="message">إن كنت أنت من غيّرها، فلا حاجة إلى أي إجراء.</p>
<p class="message">وإن لم تكن أنت، فمن أجرى التغيير يستطيع الدخول باسمك الآن. غيّر كلمة المرور فورًا وراجع إعدادات الأمان.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0018-000000000003', '43000000-0000-0000-0002-000000000018', N'tr', N'Parolanız değiştirildi',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Parolanız değiştirildi</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{{ Platform.Name }} hesabınızın parolası az önce değiştirildi. Ayarlarınıza bağlı olarak bu, diğer cihazlarınızdaki oturumlarınızı da kapatmış olabilir.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">Hesabınızdaki geçiş anahtarları</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: eklendi {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}son kullanım {{ passkey.LastUsedAt }}{% else %}hiç kullanılmadı{% endif %}<br />{% endfor %}Tanımadığınız biri varsa güvenlik ayarlarınızdan kaldırın.</p>
</div>{% endif %}
<p class="message">Bunu siz yaptıysanız yapmanız gereken başka bir şey yok.</p>
<p class="message">Siz yapmadıysanız, değişikliği yapan kişi şu anda sizin adınıza giriş yapabilir. Parolanızı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0018-000000000004', '43000000-0000-0000-0002-000000000018', N'fr', N'Votre mot de passe a été modifié',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Votre mot de passe a été modifié</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Le mot de passe de votre compte {{ Platform.Name }} vient d''être modifié. Selon vos paramètres, cela peut aussi vous avoir déconnecté sur vos autres appareils.</p>
<div class="notice">
    <p class="notice-title">Quand</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">Les clés d''accès de votre compte</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: ajoutée le {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}dernière utilisation {{ passkey.LastUsedAt }}{% else %}jamais utilisée{% endif %}<br />{% endfor %}Si vous n''en reconnaissez pas une, supprimez-la dans vos paramètres de sécurité.</p>
</div>{% endif %}
<p class="message">Si c''était vous, il n''y a rien d''autre à faire.</p>
<p class="message">Sinon, la personne qui a fait ce changement peut se connecter à votre place dès maintenant. Changez votre mot de passe immédiatement et vérifiez vos paramètres de sécurité.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0018-000000000005', '43000000-0000-0000-0002-000000000018', N'zh', N'您的密码已修改',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>您的密码已修改</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">您的 {{ Platform.Name }} 账户密码刚刚被修改。视您的设置而定，这可能同时让您在其他设备上退出了登录。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">您账户中的通行密钥</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: 添加于 {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}上次使用 {{ passkey.LastUsedAt }}{% else %}从未使用{% endif %}<br />{% endfor %}如有您不认识的，请在安全设置中将其删除。</p>
</div>{% endif %}
<p class="message">如果这是您本人操作，无需其他处理。</p>
<p class="message">如果不是，进行此修改的人现在就能以您的身份登录。请立即修改密码并检查安全设置。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0018-000000000006', '43000000-0000-0000-0002-000000000018', N'ur', N'آپ کا پاس ورڈ تبدیل کر دیا گیا',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>آپ کا پاس ورڈ تبدیل کر دیا گیا</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">آپ کے {{ Platform.Name }} اکاؤنٹ کا پاس ورڈ ابھی تبدیل کیا گیا ہے۔ آپ کی ترتیبات کے مطابق ممکن ہے اس سے آپ کے دوسرے آلات پر بھی سائن آؤٹ ہو گیا ہو۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">آپ کے اکاؤنٹ کی پاس کیز</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: شامل کی گئی {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}آخری استعمال {{ passkey.LastUsedAt }}{% else %}کبھی استعمال نہیں ہوئی{% endif %}<br />{% endfor %}اگر آپ ان میں سے کسی کو نہیں پہچانتے تو اسے حفاظتی ترتیبات سے ہٹا دیں۔</p>
</div>{% endif %}
<p class="message">اگر یہ آپ نے کیا ہے تو مزید کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر آپ نے نہیں کیا تو جس نے یہ تبدیلی کی ہے وہ ابھی آپ کی حیثیت سے سائن اِن کر سکتا ہے۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0018-000000000007', '43000000-0000-0000-0002-000000000018', N'fa', N'رمز عبور شما تغییر کرد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>رمز عبور شما تغییر کرد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">رمز عبور حساب شما در {{ Platform.Name }} هم‌اکنون تغییر کرد. بسته به تنظیمات شما، ممکن است این کار شما را روی دستگاه‌های دیگرتان نیز خارج کرده باشد.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ ChangedAt }}</p>
</div>
{% if PasskeyCount > 0 %}<div class="notice">
    <p class="notice-title">کلیدهای عبور حساب شما</p>
    <p class="notice-text">{% for passkey in Passkeys %}{{ passkey.Name }}: افزوده شده در {{ passkey.CreatedAt }}, {% if passkey.LastUsedAt %}آخرین استفاده {{ passkey.LastUsedAt }}{% else %}هرگز استفاده نشده{% endif %}<br />{% endfor %}اگر یکی را نمی‌شناسید، آن را از تنظیمات امنیتی حذف کنید.</p>
</div>{% endif %}
<p class="message">اگر این کار را شما انجام داده‌اید، اقدام دیگری لازم نیست.</p>
<p class="message">اگر شما نبوده‌اید، هر کس این تغییر را انجام داده هم‌اکنون می‌تواند به جای شما وارد شود. بی‌درنگ رمز عبور را تغییر دهید و تنظیمات امنیتی را بررسی کنید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0002-000000000018'
    WHERE [Id] = '42000000-0000-0000-0000-000000000018'
      AND [PublishedVersionId] = '43000000-0000-0000-0000-000000000018';

    PRINT 'Created password-changed template version 2 (7 translations)';
END
ELSE
BEGIN
    PRINT 'password-changed template version 2 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 19: registration-verification (global, Email channel)
--
-- The first message a would-be account ever receives, sent before any Users
-- row exists. No greeting by name: there is nobody to greet yet. The notice
-- says so in as many words - "no account has been created" - because the
-- reader who did not start this needs to know nothing is theirs to undo.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000019')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000019', '40000000-0000-0000-0000-000000000019', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000019', '42000000-0000-0000-0000-000000000019', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0019-000000000001', '43000000-0000-0000-0000-000000000019', N'en', N'Confirm your email address to create your account',
N'<div class="header">
    <p class="eyebrow">Create your account</p>
    <h1>Confirm your email address</h1>
</div>
<p class="message">Hello,</p>
<p class="message">Enter the code below to confirm this email address and continue creating your {{ Platform.Name }} account. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Security notice</p>
    <p class="notice-text">If you did not start creating an account, you can safely ignore this email: no account has been created, and none will be without this code. Never share this code with anyone — {{ Platform.Name }} will never ask you for it.</p>
</div>'),
    ('44000000-0000-0000-0019-000000000002', '43000000-0000-0000-0000-000000000019', N'ar', N'تأكيد بريدك الإلكتروني لإنشاء حسابك',
N'<div class="header">
    <p class="eyebrow">إنشاء حساب</p>
    <h1>تأكيد عنوان بريدك الإلكتروني</h1>
</div>
<p class="message">مرحبًا،</p>
<p class="message">أدخل الرمز أدناه لتأكيد هذا العنوان ومتابعة إنشاء حسابك على {{ Platform.Name }}. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تنبيه أمني</p>
    <p class="notice-text">إن لم تكن أنت من بدأ إنشاء حساب، فتجاهل هذا البريد بأمان: لم يُنشأ أي حساب، ولن يُنشأ بدون هذا الرمز. لا تشارك هذا الرمز مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا.</p>
</div>'),
    ('44000000-0000-0000-0019-000000000003', '43000000-0000-0000-0000-000000000019', N'tr', N'Hesabınızı oluşturmak için e-posta adresinizi doğrulayın',
N'<div class="header">
    <p class="eyebrow">Hesap oluşturma</p>
    <h1>E-posta adresinizi onaylayın</h1>
</div>
<p class="message">Merhaba,</p>
<p class="message">Bu e-posta adresini onaylamak ve {{ Platform.Name }} hesabınızı oluşturmaya devam etmek için aşağıdaki kodu girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Güvenlik uyarısı</p>
    <p class="notice-text">Hesap oluşturmaya siz başlamadıysanız bu e-postayı güvenle yok sayabilirsiniz: hiçbir hesap oluşturulmadı ve bu kod olmadan oluşturulmayacak. Bu kodu asla kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden hiçbir zaman istemez.</p>
</div>'),
    ('44000000-0000-0000-0019-000000000004', '43000000-0000-0000-0000-000000000019', N'fr', N'Confirmez votre adresse e-mail pour créer votre compte',
N'<div class="header">
    <p class="eyebrow">Création de compte</p>
    <h1>Confirmez votre adresse e-mail</h1>
</div>
<p class="message">Bonjour,</p>
<p class="message">Saisissez le code ci-dessous pour confirmer cette adresse e-mail et poursuivre la création de votre compte {{ Platform.Name }}. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Avis de sécurité</p>
    <p class="notice-text">Si vous n''avez pas commencé à créer un compte, vous pouvez ignorer cet e-mail en toute sécurité : aucun compte n''a été créé, et aucun ne le sera sans ce code. Ne partagez jamais ce code — {{ Platform.Name }} ne vous le demandera jamais.</p>
</div>'),
    ('44000000-0000-0000-0019-000000000005', '43000000-0000-0000-0000-000000000019', N'zh', N'验证您的邮箱地址以创建账户',
N'<div class="header">
    <p class="eyebrow">创建账户</p>
    <h1>确认您的邮箱地址</h1>
</div>
<p class="message">您好，</p>
<p class="message">请输入以下验证码以确认此邮箱地址，并继续创建您的 {{ Platform.Name }} 账户。验证码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">安全提示</p>
    <p class="notice-text">如果您并未开始创建账户，请放心忽略此邮件：没有任何账户被创建，没有此验证码也不会创建。请勿与任何人分享此验证码 — {{ Platform.Name }} 绝不会向您索取。</p>
</div>'),
    ('44000000-0000-0000-0019-000000000006', '43000000-0000-0000-0000-000000000019', N'ur', N'اکاؤنٹ بنانے کے لیے اپنے ای میل ایڈریس کی تصدیق کریں',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ بنانا</p>
    <h1>اپنے ای میل ایڈریس کی تصدیق کریں</h1>
</div>
<p class="message">السلام علیکم،</p>
<p class="message">اس ای میل ایڈریس کی تصدیق اور اپنا {{ Platform.Name }} اکاؤنٹ بنانا جاری رکھنے کے لیے نیچے دیا گیا کوڈ درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">حفاظتی نوٹس</p>
    <p class="notice-text">اگر آپ نے اکاؤنٹ بنانا شروع نہیں کیا تو آپ اس ای میل کو بحفاظت نظر انداز کر سکتے ہیں: کوئی اکاؤنٹ نہیں بنایا گیا، اور اس کوڈ کے بغیر بنایا بھی نہیں جائے گا۔ یہ کوڈ کبھی کسی کے ساتھ شیئر نہ کریں — {{ Platform.Name }} کبھی آپ سے یہ کوڈ نہیں مانگے گا۔</p>
</div>'),
    ('44000000-0000-0000-0019-000000000007', '43000000-0000-0000-0000-000000000019', N'fa', N'برای ساخت حساب، آدرس ایمیل خود را تأیید کنید',
N'<div class="header">
    <p class="eyebrow">ساخت حساب</p>
    <h1>آدرس ایمیل خود را تأیید کنید</h1>
</div>
<p class="message">سلام،</p>
<p class="message">برای تأیید این آدرس ایمیل و ادامهٔ ساخت حساب {{ Platform.Name }} خود، کد زیر را وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">هشدار امنیتی</p>
    <p class="notice-text">اگر شما ساخت حساب را آغاز نکرده‌اید، می‌توانید با خیال راحت این ایمیل را نادیده بگیرید: هیچ حسابی ساخته نشده و بدون این کد نیز ساخته نخواهد شد. این کد را هرگز با کسی به اشتراک نگذارید — {{ Platform.Name }} هرگز آن را از شما نمی‌خواهد.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000019'
    WHERE [Id] = '42000000-0000-0000-0000-000000000019';

    PRINT 'Created registration-verification template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'registration-verification template already exists';
END
GO

-- ============================================================
-- Template 20: registration-attempt-existing-account (global, Email channel)
--
-- Sent instead of a code when the typed address already has an account or is
-- reserved after a deletion. One template for both, and the copy names
-- neither: it says the address cannot be used for a NEW account, that nothing
-- was created and nothing changed, and how to sign in or reset a forgotten
-- password. No greeting by name - a reserved address has nobody to greet, and
-- the two cases must render the same.
--
-- Deliberately NOT a security alert: nothing happened to the account, and the
-- person who typed the address never received a code. The button goes to the
-- ordinary sign-in page and the inline link to the ordinary forgotten-password
-- page; neither carries a token, so a mail scanner's prefetch does nothing.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000020')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000020', '40000000-0000-0000-0000-000000000020', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000020', '42000000-0000-0000-0000-000000000020', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0020-000000000001', '43000000-0000-0000-0000-000000000020', N'en', N'A sign-up was attempted with your email address',
N'<div class="header">
    <p class="eyebrow">Account notice</p>
    <h1>This address cannot be used for a new account</h1>
</div>
<p class="message">Hello,</p>
<p class="message">Someone — perhaps you — just tried to create a new {{ Platform.Name }} account with this email address. This address cannot be used to create a new account, so nothing was created and nothing about any existing account has changed.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">If you have an account with us, you can sign in as usual. If you have forgotten your password, you can <a href="{{ ResetPasswordLink }}">reset it</a>.</p>
<p class="message">If this was not you, no action is required: whoever tried did not receive a code and cannot reach your account this way.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Sign in</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0020-000000000002', '43000000-0000-0000-0000-000000000020', N'ar', N'محاولة إنشاء حساب بعنوان بريدك الإلكتروني',
N'<div class="header">
    <p class="eyebrow">تنبيه بخصوص الحساب</p>
    <h1>لا يمكن استعمال هذا العنوان لإنشاء حساب جديد</h1>
</div>
<p class="message">مرحبًا،</p>
<p class="message">حاول شخص ما — ربما أنت — للتوّ إنشاء حساب جديد على {{ Platform.Name }} بعنوان البريد هذا. لا يمكن استعمال هذا العنوان لإنشاء حساب جديد، فلم يُنشأ شيء ولم يتغيّر شيء في أي حساب قائم.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">إن كان لك حساب لدينا، فادخل كالمعتاد. وإن نسيت كلمة المرور، فيمكنك <a href="{{ ResetPasswordLink }}">إعادة تعيينها</a>.</p>
<p class="message">وإن لم تكن أنت من حاول، فلا حاجة إلى أي إجراء: من حاول لم يتلقَّ أي رمز ولا يستطيع الوصول إلى حسابك بهذه الطريقة.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">تسجيل الدخول</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0020-000000000003', '43000000-0000-0000-0000-000000000020', N'tr', N'E-posta adresinizle bir hesap oluşturma girişimi',
N'<div class="header">
    <p class="eyebrow">Hesap bildirimi</p>
    <h1>Bu adres yeni bir hesap için kullanılamaz</h1>
</div>
<p class="message">Merhaba,</p>
<p class="message">Birisi — belki de siz — az önce bu e-posta adresiyle yeni bir {{ Platform.Name }} hesabı oluşturmayı denedi. Bu adres yeni bir hesap oluşturmak için kullanılamaz; bu nedenle hiçbir şey oluşturulmadı ve mevcut bir hesapta hiçbir şey değişmedi.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">Bizde bir hesabınız varsa her zamanki gibi giriş yapabilirsiniz. Parolanızı unuttuysanız <a href="{{ ResetPasswordLink }}">sıfırlayabilirsiniz</a>.</p>
<p class="message">Bunu siz yapmadıysanız yapmanız gereken bir şey yok: deneyen kişi bir kod almadı ve bu yolla hesabınıza ulaşamaz.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Giriş yap</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0020-000000000004', '43000000-0000-0000-0000-000000000020', N'fr', N'Tentative de création de compte avec votre adresse e-mail',
N'<div class="header">
    <p class="eyebrow">Information sur le compte</p>
    <h1>Cette adresse ne peut pas servir à créer un nouveau compte</h1>
</div>
<p class="message">Bonjour,</p>
<p class="message">Quelqu''un — peut-être vous — vient d''essayer de créer un nouveau compte {{ Platform.Name }} avec cette adresse e-mail. Cette adresse ne peut pas servir à créer un nouveau compte : rien n''a été créé et rien n''a changé sur un compte existant.</p>
<div class="notice">
    <p class="notice-title">Quand</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">Si vous avez un compte chez nous, connectez-vous comme d''habitude. Si vous avez oublié votre mot de passe, vous pouvez <a href="{{ ResetPasswordLink }}">le réinitialiser</a>.</p>
<p class="message">Si ce n''était pas vous, aucune action n''est nécessaire : la personne qui a essayé n''a reçu aucun code et ne peut pas accéder à votre compte de cette manière.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Se connecter</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0020-000000000005', '43000000-0000-0000-0000-000000000020', N'zh', N'有人尝试使用您的邮箱地址创建账户',
N'<div class="header">
    <p class="eyebrow">账户通知</p>
    <h1>此地址无法用于创建新账户</h1>
</div>
<p class="message">您好，</p>
<p class="message">有人（也许是您本人）刚刚尝试使用此邮箱地址创建新的 {{ Platform.Name }} 账户。此地址无法用于创建新账户，因此没有创建任何内容，现有账户也没有任何变化。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">如果您在我们这里有账户，请照常登录。如果您忘记了密码，可以<a href="{{ ResetPasswordLink }}">重置密码</a>。</p>
<p class="message">如果这不是您本人操作，则无需任何处理：尝试者没有收到验证码，也无法通过这种方式访问您的账户。</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">登录</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0020-000000000006', '43000000-0000-0000-0000-000000000020', N'ur', N'آپ کے ای میل ایڈریس سے اکاؤنٹ بنانے کی کوشش',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی اطلاع</p>
    <h1>یہ ایڈریس نئے اکاؤنٹ کے لیے استعمال نہیں ہو سکتا</h1>
</div>
<p class="message">السلام علیکم،</p>
<p class="message">کسی نے — شاید آپ نے — ابھی اس ای میل ایڈریس سے نیا {{ Platform.Name }} اکاؤنٹ بنانے کی کوشش کی۔ یہ ایڈریس نیا اکاؤنٹ بنانے کے لیے استعمال نہیں ہو سکتا، اس لیے کچھ نہیں بنا اور کسی موجودہ اکاؤنٹ میں کوئی تبدیلی نہیں ہوئی۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">اگر ہمارے پاس آپ کا اکاؤنٹ ہے تو معمول کے مطابق سائن اِن کریں۔ اگر آپ پاس ورڈ بھول گئے ہیں تو اسے <a href="{{ ResetPasswordLink }}">دوبارہ ترتیب دے سکتے ہیں</a>۔</p>
<p class="message">اگر یہ کوشش آپ کی نہیں تھی تو کچھ کرنے کی ضرورت نہیں: کوشش کرنے والے کو کوئی کوڈ نہیں ملا اور وہ اس طریقے سے آپ کے اکاؤنٹ تک نہیں پہنچ سکتا۔</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">سائن اِن کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0020-000000000007', '43000000-0000-0000-0000-000000000020', N'fa', N'تلاش برای ساخت حساب با آدرس ایمیل شما',
N'<div class="header">
    <p class="eyebrow">اطلاعیهٔ حساب</p>
    <h1>این آدرس برای ساخت حساب جدید قابل استفاده نیست</h1>
</div>
<p class="message">سلام،</p>
<p class="message">کسی — شاید خود شما — هم‌اکنون تلاش کرد با این آدرس ایمیل یک حساب جدید {{ Platform.Name }} بسازد. این آدرس برای ساخت حساب جدید قابل استفاده نیست؛ بنابراین چیزی ساخته نشد و در هیچ حساب موجودی تغییری رخ نداد.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">اگر نزد ما حسابی دارید، مانند همیشه وارد شوید. اگر رمز عبور خود را فراموش کرده‌اید، می‌توانید <a href="{{ ResetPasswordLink }}">آن را بازنشانی کنید</a>.</p>
<p class="message">اگر این تلاش از سوی شما نبوده، اقدامی لازم نیست: کسی که تلاش کرده هیچ کدی دریافت نکرده و از این راه نمی‌تواند به حساب شما دسترسی پیدا کند.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">ورود</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000020'
    WHERE [Id] = '42000000-0000-0000-0000-000000000020';

    PRINT 'Created registration-attempt-existing-account template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'registration-attempt-existing-account template already exists';
END
GO

-- ============================================================
-- Template 21: two-factor-changed (global, Email channel)
--
-- Sent whenever the second factor on an account moves: turned on or off, new
-- recovery codes, a replaced authenticator, or an administrator's reset. One
-- template for every kind, told apart by ChangeKind, so it is the first seeded
-- template with Liquid logic ({% case %} and {% if %}); the renderer's default
-- Fluid parser handles both. A kind this version does not know yet falls to
-- the {% else %} wording rather than to an empty heading: later items add
-- kinds of their own in a new version, and a sender may reach production first.
--
-- DeviceName is optional (an administrator's reset has no device of the
-- owner's to name), so its line is printed only when it carries a value.
-- One "if this was not you" line, worded "did not make or ask for" so that it
-- also fits a reset the owner requested from an administrator. The link goes
-- to the ordinary security page, never a tokenized one-click undo: mail
-- scanners prefetch links.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000021')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000021', '40000000-0000-0000-0000-000000000021', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000021', '42000000-0000-0000-0000-000000000021', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0021-000000000001', '43000000-0000-0000-0000-000000000021', N'en', N'Two-factor authentication changed on your account',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}Two-factor authentication was turned on{% when "disabled" %}Two-factor authentication was turned off{% when "recovery-codes-regenerated" %}New recovery codes were created{% when "authenticator-replaced" %}Your authenticator app was replaced{% when "reset-by-administrator" %}An administrator reset your two-factor authentication{% else %}Your two-factor authentication changed{% endcase %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}Two-factor authentication was just turned on for your {{ Platform.Name }} account. Signing in now asks for a code from your authenticator app as well as your password.{% when "disabled" %}Two-factor authentication was just turned off for your {{ Platform.Name }} account. Signing in no longer asks for a code from your authenticator app.{% when "recovery-codes-regenerated" %}New recovery codes were just created for your {{ Platform.Name }} account. Your previous recovery codes no longer work.{% when "authenticator-replaced" %}The authenticator app linked to your {{ Platform.Name }} account was just replaced. Codes from your previous app no longer work.{% when "reset-by-administrator" %}An administrator just reset two-factor authentication on your {{ Platform.Name }} account. Codes from your previous authenticator app and your old recovery codes no longer work. Set up two-factor authentication again from your security settings.{% else %}The two-factor authentication settings of your {{ Platform.Name }} account were just changed.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Change details</p>
    <p class="notice-text">When: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Device: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">If you did not make or ask for this change, someone else may be able to sign in as you. Change your password now and review your security settings. If you can no longer sign in, contact your administrator.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0021-000000000002', '43000000-0000-0000-0000-000000000021', N'ar', N'تغيّرت المصادقة الثنائية في حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}فُعّلت المصادقة الثنائية{% when "disabled" %}عُطّلت المصادقة الثنائية{% when "recovery-codes-regenerated" %}أُنشئت رموز استرداد جديدة{% when "authenticator-replaced" %}استُبدل تطبيق المصادقة{% when "reset-by-administrator" %}أعاد مسؤول ضبط المصادقة الثنائية في حسابك{% else %}تغيّرت المصادقة الثنائية في حسابك{% endcase %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}فُعّلت للتوّ المصادقة الثنائية في حسابك على {{ Platform.Name }}. وأصبح تسجيل الدخول يطلب رمزًا من تطبيق المصادقة إلى جانب كلمة المرور.{% when "disabled" %}عُطّلت للتوّ المصادقة الثنائية في حسابك على {{ Platform.Name }}. ولم يعد تسجيل الدخول يطلب رمزًا من تطبيق المصادقة.{% when "recovery-codes-regenerated" %}أُنشئت للتوّ رموز استرداد جديدة لحسابك على {{ Platform.Name }}. ولم تعد رموز الاسترداد السابقة تعمل.{% when "authenticator-replaced" %}استُبدل للتوّ تطبيق المصادقة المرتبط بحسابك على {{ Platform.Name }}. ولم تعد رموز التطبيق السابق تعمل.{% when "reset-by-administrator" %}أعاد مسؤول للتوّ ضبط المصادقة الثنائية في حسابك على {{ Platform.Name }}. فلم تعد رموز تطبيق المصادقة السابق ولا رموز الاسترداد القديمة تعمل. أعد إعداد المصادقة الثنائية من إعدادات الأمان.{% else %}تغيّرت للتوّ إعدادات المصادقة الثنائية في حسابك على {{ Platform.Name }}.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تفاصيل التغيير</p>
    <p class="notice-text">الوقت: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />الجهاز: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">إن لم تُجرِ هذا التغيير ولم تطلبه، فقد يستطيع غيرك الدخول باسمك. غيّر كلمة المرور الآن وراجع إعدادات الأمان. وإن لم تعد تستطيع الدخول، فتواصل مع المسؤول.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0021-000000000003', '43000000-0000-0000-0000-000000000021', N'tr', N'Hesabınızda iki adımlı doğrulama değişti',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}İki adımlı doğrulama açıldı{% when "disabled" %}İki adımlı doğrulama kapatıldı{% when "recovery-codes-regenerated" %}Yeni kurtarma kodları oluşturuldu{% when "authenticator-replaced" %}Doğrulayıcı uygulamanız değiştirildi{% when "reset-by-administrator" %}Bir yönetici iki adımlı doğrulamanızı sıfırladı{% else %}İki adımlı doğrulamanız değişti{% endcase %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}{{ Platform.Name }} hesabınızda iki adımlı doğrulama az önce açıldı. Giriş yaparken artık parolanızın yanı sıra doğrulayıcı uygulamanızdan bir kod da istenecek.{% when "disabled" %}{{ Platform.Name }} hesabınızda iki adımlı doğrulama az önce kapatıldı. Giriş yaparken artık doğrulayıcı uygulamanızdan kod istenmeyecek.{% when "recovery-codes-regenerated" %}{{ Platform.Name }} hesabınız için az önce yeni kurtarma kodları oluşturuldu. Önceki kurtarma kodlarınız artık çalışmıyor.{% when "authenticator-replaced" %}{{ Platform.Name }} hesabınıza bağlı doğrulayıcı uygulama az önce değiştirildi. Önceki uygulamanızdaki kodlar artık çalışmıyor.{% when "reset-by-administrator" %}Bir yönetici {{ Platform.Name }} hesabınızdaki iki adımlı doğrulamayı az önce sıfırladı. Önceki doğrulayıcı uygulamanızdaki kodlar ve eski kurtarma kodlarınız artık çalışmıyor. İki adımlı doğrulamayı güvenlik ayarlarınızdan yeniden kurun.{% else %}{{ Platform.Name }} hesabınızın iki adımlı doğrulama ayarları az önce değiştirildi.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Değişiklik ayrıntıları</p>
    <p class="notice-text">Zaman: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Cihaz: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">Bu değişikliği siz yapmadıysanız ve talep de etmediyseniz, başka biri sizin adınıza giriş yapabilir. Parolanızı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin. Artık giriş yapamıyorsanız yöneticinize başvurun.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0021-000000000004', '43000000-0000-0000-0000-000000000021', N'fr', N'L''authentification à deux facteurs de votre compte a changé',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}L''authentification à deux facteurs a été activée{% when "disabled" %}L''authentification à deux facteurs a été désactivée{% when "recovery-codes-regenerated" %}De nouveaux codes de récupération ont été créés{% when "authenticator-replaced" %}Votre application d''authentification a été remplacée{% when "reset-by-administrator" %}Un administrateur a réinitialisé votre authentification à deux facteurs{% else %}Votre authentification à deux facteurs a changé{% endcase %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}L''authentification à deux facteurs vient d''être activée sur votre compte {{ Platform.Name }}. La connexion demande désormais un code de votre application d''authentification en plus de votre mot de passe.{% when "disabled" %}L''authentification à deux facteurs vient d''être désactivée sur votre compte {{ Platform.Name }}. La connexion ne demande plus de code de votre application d''authentification.{% when "recovery-codes-regenerated" %}De nouveaux codes de récupération viennent d''être créés pour votre compte {{ Platform.Name }}. Vos anciens codes de récupération ne fonctionnent plus.{% when "authenticator-replaced" %}L''application d''authentification associée à votre compte {{ Platform.Name }} vient d''être remplacée. Les codes de votre ancienne application ne fonctionnent plus.{% when "reset-by-administrator" %}Un administrateur vient de réinitialiser l''authentification à deux facteurs de votre compte {{ Platform.Name }}. Les codes de votre ancienne application d''authentification et vos anciens codes de récupération ne fonctionnent plus. Configurez de nouveau l''authentification à deux facteurs depuis vos paramètres de sécurité.{% else %}Les paramètres d''authentification à deux facteurs de votre compte {{ Platform.Name }} viennent d''être modifiés.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Détails de la modification</p>
    <p class="notice-text">Date : {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Appareil : {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">Si vous n''avez ni fait ni demandé cette modification, quelqu''un d''autre pourrait se connecter à votre place. Changez votre mot de passe immédiatement et vérifiez vos paramètres de sécurité. Si vous ne pouvez plus vous connecter, contactez votre administrateur.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0021-000000000005', '43000000-0000-0000-0000-000000000021', N'zh', N'您账户的双重认证已更改',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}双重认证已开启{% when "disabled" %}双重认证已关闭{% when "recovery-codes-regenerated" %}已生成新的恢复代码{% when "authenticator-replaced" %}您的验证器应用已更换{% when "reset-by-administrator" %}管理员已重置您的双重认证{% else %}您的双重认证已更改{% endcase %}</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}您的 {{ Platform.Name }} 账户刚刚开启了双重认证。今后登录时，除密码外还需要输入验证器应用中的代码。{% when "disabled" %}您的 {{ Platform.Name }} 账户刚刚关闭了双重认证。今后登录时不再需要验证器应用中的代码。{% when "recovery-codes-regenerated" %}您的 {{ Platform.Name }} 账户刚刚生成了新的恢复代码。之前的恢复代码已失效。{% when "authenticator-replaced" %}与您的 {{ Platform.Name }} 账户关联的验证器应用刚刚被更换。之前应用中的代码已失效。{% when "reset-by-administrator" %}管理员刚刚重置了您 {{ Platform.Name }} 账户的双重认证。之前验证器应用中的代码和旧的恢复代码均已失效。请在安全设置中重新设置双重认证。{% else %}您的 {{ Platform.Name }} 账户的双重认证设置刚刚被更改。{% endcase %}</p>
<div class="notice">
    <p class="notice-title">更改详情</p>
    <p class="notice-text">时间：{{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />设备：{{ DeviceName }}{% endif %}</p>
</div>
<p class="message">如果此更改不是您本人进行或申请的，其他人可能能够以您的身份登录。请立即修改密码并检查安全设置。如果您已无法登录，请联系管理员。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0021-000000000006', '43000000-0000-0000-0000-000000000021', N'ur', N'آپ کے اکاؤنٹ کی دو مرحلہ توثیق تبدیل ہو گئی',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}دو مرحلہ توثیق فعال کر دی گئی{% when "disabled" %}دو مرحلہ توثیق غیر فعال کر دی گئی{% when "recovery-codes-regenerated" %}نئے ریکوری کوڈ بنائے گئے{% when "authenticator-replaced" %}آپ کی تصدیقی ایپ تبدیل کر دی گئی{% when "reset-by-administrator" %}ایک منتظم نے آپ کی دو مرحلہ توثیق ری سیٹ کر دی{% else %}آپ کی دو مرحلہ توثیق تبدیل ہو گئی{% endcase %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}آپ کے {{ Platform.Name }} اکاؤنٹ پر ابھی دو مرحلہ توثیق فعال کی گئی ہے۔ اب سائن اِن کرتے وقت پاس ورڈ کے ساتھ آپ کی تصدیقی ایپ کا کوڈ بھی مانگا جائے گا۔{% when "disabled" %}آپ کے {{ Platform.Name }} اکاؤنٹ پر ابھی دو مرحلہ توثیق غیر فعال کی گئی ہے۔ اب سائن اِن کرتے وقت تصدیقی ایپ کا کوڈ نہیں مانگا جائے گا۔{% when "recovery-codes-regenerated" %}آپ کے {{ Platform.Name }} اکاؤنٹ کے لیے ابھی نئے ریکوری کوڈ بنائے گئے ہیں۔ پچھلے ریکوری کوڈ اب کام نہیں کرتے۔{% when "authenticator-replaced" %}آپ کے {{ Platform.Name }} اکاؤنٹ سے منسلک تصدیقی ایپ ابھی تبدیل کی گئی ہے۔ پچھلی ایپ کے کوڈ اب کام نہیں کرتے۔{% when "reset-by-administrator" %}ایک منتظم نے ابھی آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق ری سیٹ کی ہے۔ پچھلی تصدیقی ایپ کے کوڈ اور پرانے ریکوری کوڈ اب کام نہیں کرتے۔ اپنی حفاظتی ترتیبات سے دو مرحلہ توثیق دوبارہ ترتیب دیں۔{% else %}آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق کی ترتیبات ابھی تبدیل کی گئی ہیں۔{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تبدیلی کی تفصیلات</p>
    <p class="notice-text">وقت: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />آلہ: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">اگر یہ تبدیلی آپ نے نہیں کی اور نہ ہی اس کی درخواست کی، تو کوئی اور آپ کی حیثیت سے سائن اِن کر سکتا ہے۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔ اگر آپ اب سائن اِن نہیں کر سکتے تو اپنے منتظم سے رابطہ کریں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0021-000000000007', '43000000-0000-0000-0000-000000000021', N'fa', N'احراز هویت دومرحله‌ای حساب شما تغییر کرد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}احراز هویت دومرحله‌ای فعال شد{% when "disabled" %}احراز هویت دومرحله‌ای غیرفعال شد{% when "recovery-codes-regenerated" %}کدهای بازیابی جدید ساخته شد{% when "authenticator-replaced" %}برنامهٔ احراز هویت شما جایگزین شد{% when "reset-by-administrator" %}یک مدیر احراز هویت دومرحله‌ای شما را بازنشانی کرد{% else %}احراز هویت دومرحله‌ای شما تغییر کرد{% endcase %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}احراز هویت دومرحله‌ای برای حساب شما در {{ Platform.Name }} هم‌اکنون فعال شد. از این پس ورود، علاوه بر رمز عبور، کدی از برنامهٔ احراز هویت شما نیز می‌خواهد.{% when "disabled" %}احراز هویت دومرحله‌ای برای حساب شما در {{ Platform.Name }} هم‌اکنون غیرفعال شد. از این پس ورود دیگر کدی از برنامهٔ احراز هویت نمی‌خواهد.{% when "recovery-codes-regenerated" %}هم‌اکنون کدهای بازیابی جدیدی برای حساب شما در {{ Platform.Name }} ساخته شد. کدهای بازیابی قبلی دیگر کار نمی‌کنند.{% when "authenticator-replaced" %}برنامهٔ احراز هویت متصل به حساب شما در {{ Platform.Name }} هم‌اکنون جایگزین شد. کدهای برنامهٔ قبلی دیگر کار نمی‌کنند.{% when "reset-by-administrator" %}یک مدیر هم‌اکنون احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} را بازنشانی کرد. کدهای برنامهٔ احراز هویت قبلی و کدهای بازیابی قدیمی دیگر کار نمی‌کنند. احراز هویت دومرحله‌ای را از تنظیمات امنیتی دوباره راه‌اندازی کنید.{% else %}تنظیمات احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} هم‌اکنون تغییر کرد.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">جزئیات تغییر</p>
    <p class="notice-text">زمان: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />دستگاه: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">اگر این تغییر را نه خودتان انجام داده‌اید و نه درخواستش را داده‌اید، ممکن است شخص دیگری بتواند به جای شما وارد شود. بی‌درنگ رمز عبور را تغییر دهید و تنظیمات امنیتی را بررسی کنید. اگر دیگر نمی‌توانید وارد شوید، با مدیر سیستم تماس بگیرید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000021'
    WHERE [Id] = '42000000-0000-0000-0000-000000000021';

    PRINT 'Created two-factor-changed template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-changed template already exists';
END
GO

-- ============================================================
-- Template 21, version 2: two-factor-changed, with the emailed code's kinds (S24)
--
-- Version 1 names five kinds; S24 adds three: the emailed code switched on
-- ("email-code-enabled", also when it took the place of an authenticator app,
-- which its wording covers), switched off ("email-code-disabled"), and an
-- authenticator app taking its place ("authenticator-replaced-email-code"). Version 1
-- would print its {% else %} wording for them. Seeds are the final state: a fresh
-- database creates version 1 above and then this one; an existing one, which
-- already holds version 1, gains only this one.
--
-- Published only while the seeded version 1 is the published one: a version an
-- administrator wrote and published stays published, and prints the {% else %}
-- wording for the two new kinds until they add them. The version number is the
-- next free one, so a version an administrator added is never collided with.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000021')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0002-000000000021')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0002-000000000021', '42000000-0000-0000-0000-000000000021',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'Adds the emailed code switched on and off (S24)', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000021';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0002-0021-000000000001', '43000000-0000-0000-0002-000000000021', N'en', N'Two-factor authentication changed on your account',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}Two-factor authentication was turned on{% when "disabled" %}Two-factor authentication was turned off{% when "recovery-codes-regenerated" %}New recovery codes were created{% when "authenticator-replaced" %}Your authenticator app was replaced{% when "reset-by-administrator" %}An administrator reset your two-factor authentication{% when "email-code-enabled" %}Sign-in codes by email were turned on{% when "email-code-disabled" %}Sign-in codes by email were turned off{% when "authenticator-replaced-email-code" %}An authenticator app replaced your codes by email{% else %}Your two-factor authentication changed{% endcase %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}Two-factor authentication was just turned on for your {{ Platform.Name }} account. Signing in now asks for a code from your authenticator app as well as your password.{% when "disabled" %}Two-factor authentication was just turned off for your {{ Platform.Name }} account. Signing in no longer asks for a code from your authenticator app.{% when "recovery-codes-regenerated" %}New recovery codes were just created for your {{ Platform.Name }} account. Your previous recovery codes no longer work.{% when "authenticator-replaced" %}The authenticator app linked to your {{ Platform.Name }} account was just replaced. Codes from your previous app no longer work.{% when "reset-by-administrator" %}An administrator just reset two-factor authentication on your {{ Platform.Name }} account. Codes from your previous authenticator app and your old recovery codes no longer work. Set up two-factor authentication again from your security settings.{% when "email-code-enabled" %}Signing in to your {{ Platform.Name }} account now asks, after your password, for a code we email to this address. If an authenticator app was linked to your account, it no longer is, and its codes no longer work.{% when "email-code-disabled" %}Signing in to your {{ Platform.Name }} account no longer asks for a code sent to your email address.{% when "authenticator-replaced-email-code" %}An authenticator app was just linked to your {{ Platform.Name }} account in place of sign-in codes by email. Signing in now asks for a code from that app; codes sent by email, and your previous recovery codes, no longer work.{% else %}The two-factor authentication settings of your {{ Platform.Name }} account were just changed.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Change details</p>
    <p class="notice-text">When: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Device: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">If you did not make or ask for this change, someone else may be able to sign in as you. Change your password now and review your security settings. If you can no longer sign in, contact your administrator.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0021-000000000002', '43000000-0000-0000-0002-000000000021', N'ar', N'تغيّرت المصادقة الثنائية في حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}فُعّلت المصادقة الثنائية{% when "disabled" %}عُطّلت المصادقة الثنائية{% when "recovery-codes-regenerated" %}أُنشئت رموز استرداد جديدة{% when "authenticator-replaced" %}استُبدل تطبيق المصادقة{% when "reset-by-administrator" %}أعاد مسؤول ضبط المصادقة الثنائية في حسابك{% when "email-code-enabled" %}فُعّلت رموز الدخول بالبريد الإلكتروني{% when "email-code-disabled" %}عُطّلت رموز الدخول بالبريد الإلكتروني{% when "authenticator-replaced-email-code" %}حلّ تطبيق مصادقة محلّ رموز الدخول بالبريد{% else %}تغيّرت المصادقة الثنائية في حسابك{% endcase %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}فُعّلت للتوّ المصادقة الثنائية في حسابك على {{ Platform.Name }}. وأصبح تسجيل الدخول يطلب رمزًا من تطبيق المصادقة إلى جانب كلمة المرور.{% when "disabled" %}عُطّلت للتوّ المصادقة الثنائية في حسابك على {{ Platform.Name }}. ولم يعد تسجيل الدخول يطلب رمزًا من تطبيق المصادقة.{% when "recovery-codes-regenerated" %}أُنشئت للتوّ رموز استرداد جديدة لحسابك على {{ Platform.Name }}. ولم تعد رموز الاسترداد السابقة تعمل.{% when "authenticator-replaced" %}استُبدل للتوّ تطبيق المصادقة المرتبط بحسابك على {{ Platform.Name }}. ولم تعد رموز التطبيق السابق تعمل.{% when "reset-by-administrator" %}أعاد مسؤول للتوّ ضبط المصادقة الثنائية في حسابك على {{ Platform.Name }}. فلم تعد رموز تطبيق المصادقة السابق ولا رموز الاسترداد القديمة تعمل. أعد إعداد المصادقة الثنائية من إعدادات الأمان.{% when "email-code-enabled" %}أصبح تسجيل الدخول إلى حسابك على {{ Platform.Name }} يطلب، بعد كلمة المرور، رمزًا نرسله إلى هذا العنوان. وإن كان تطبيق مصادقة مرتبطًا بحسابك فلم يعد كذلك، ولم تعد رموزه تعمل.{% when "email-code-disabled" %}لم يعد تسجيل الدخول إلى حسابك على {{ Platform.Name }} يطلب رمزًا يُرسل إلى بريدك الإلكتروني.{% when "authenticator-replaced-email-code" %}رُبط للتوّ تطبيق مصادقة بحسابك على {{ Platform.Name }} بدلًا من رموز الدخول بالبريد. فصار الدخول يطلب رمزًا من ذلك التطبيق، ولم تعد الرموز المرسَلة بالبريد تعمل، ولا رموز الاسترداد السابقة.{% else %}تغيّرت للتوّ إعدادات المصادقة الثنائية في حسابك على {{ Platform.Name }}.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تفاصيل التغيير</p>
    <p class="notice-text">الوقت: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />الجهاز: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">إن لم تُجرِ هذا التغيير ولم تطلبه، فقد يستطيع غيرك الدخول باسمك. غيّر كلمة المرور الآن وراجع إعدادات الأمان. وإن لم تعد تستطيع الدخول، فتواصل مع المسؤول.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0021-000000000003', '43000000-0000-0000-0002-000000000021', N'tr', N'Hesabınızda iki adımlı doğrulama değişti',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}İki adımlı doğrulama açıldı{% when "disabled" %}İki adımlı doğrulama kapatıldı{% when "recovery-codes-regenerated" %}Yeni kurtarma kodları oluşturuldu{% when "authenticator-replaced" %}Doğrulayıcı uygulamanız değiştirildi{% when "reset-by-administrator" %}Bir yönetici iki adımlı doğrulamanızı sıfırladı{% when "email-code-enabled" %}E-postayla giriş kodları açıldı{% when "email-code-disabled" %}E-postayla giriş kodları kapatıldı{% when "authenticator-replaced-email-code" %}E-postayla giriş kodlarınızın yerini bir kimlik doğrulama uygulaması aldı{% else %}İki adımlı doğrulamanız değişti{% endcase %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}{{ Platform.Name }} hesabınızda iki adımlı doğrulama az önce açıldı. Giriş yaparken artık parolanızın yanı sıra doğrulayıcı uygulamanızdan bir kod da istenecek.{% when "disabled" %}{{ Platform.Name }} hesabınızda iki adımlı doğrulama az önce kapatıldı. Giriş yaparken artık doğrulayıcı uygulamanızdan kod istenmeyecek.{% when "recovery-codes-regenerated" %}{{ Platform.Name }} hesabınız için az önce yeni kurtarma kodları oluşturuldu. Önceki kurtarma kodlarınız artık çalışmıyor.{% when "authenticator-replaced" %}{{ Platform.Name }} hesabınıza bağlı doğrulayıcı uygulama az önce değiştirildi. Önceki uygulamanızdaki kodlar artık çalışmıyor.{% when "reset-by-administrator" %}Bir yönetici {{ Platform.Name }} hesabınızdaki iki adımlı doğrulamayı az önce sıfırladı. Önceki doğrulayıcı uygulamanızdaki kodlar ve eski kurtarma kodlarınız artık çalışmıyor. İki adımlı doğrulamayı güvenlik ayarlarınızdan yeniden kurun.{% when "email-code-enabled" %}{{ Platform.Name }} hesabınızda oturum açarken artık parolanızdan sonra bu adrese e-postayla gönderdiğimiz bir kod istenecek. Hesabınıza bağlı bir doğrulayıcı uygulama varsa artık bağlı değil ve kodları çalışmıyor.{% when "email-code-disabled" %}{{ Platform.Name }} hesabınızda oturum açarken artık e-posta adresinize gönderilen bir kod istenmeyecek.{% when "authenticator-replaced-email-code" %}{{ Platform.Name }} hesabınıza, e-postayla giriş kodlarının yerine az önce bir kimlik doğrulama uygulaması bağlandı. Giriş artık bu uygulamadan bir kod istiyor; e-postayla gönderilen kodlar ve önceki kurtarma kodlarınız artık çalışmıyor.{% else %}{{ Platform.Name }} hesabınızın iki adımlı doğrulama ayarları az önce değiştirildi.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Değişiklik ayrıntıları</p>
    <p class="notice-text">Zaman: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Cihaz: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">Bu değişikliği siz yapmadıysanız ve talep de etmediyseniz, başka biri sizin adınıza giriş yapabilir. Parolanızı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin. Artık giriş yapamıyorsanız yöneticinize başvurun.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0021-000000000004', '43000000-0000-0000-0002-000000000021', N'fr', N'L''authentification à deux facteurs de votre compte a changé',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}L''authentification à deux facteurs a été activée{% when "disabled" %}L''authentification à deux facteurs a été désactivée{% when "recovery-codes-regenerated" %}De nouveaux codes de récupération ont été créés{% when "authenticator-replaced" %}Votre application d''authentification a été remplacée{% when "reset-by-administrator" %}Un administrateur a réinitialisé votre authentification à deux facteurs{% when "email-code-enabled" %}Les codes de connexion par e-mail ont été activés{% when "email-code-disabled" %}Les codes de connexion par e-mail ont été désactivés{% when "authenticator-replaced-email-code" %}Une application d''authentification a remplacé vos codes par e-mail{% else %}Votre authentification à deux facteurs a changé{% endcase %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}L''authentification à deux facteurs vient d''être activée sur votre compte {{ Platform.Name }}. La connexion demande désormais un code de votre application d''authentification en plus de votre mot de passe.{% when "disabled" %}L''authentification à deux facteurs vient d''être désactivée sur votre compte {{ Platform.Name }}. La connexion ne demande plus de code de votre application d''authentification.{% when "recovery-codes-regenerated" %}De nouveaux codes de récupération viennent d''être créés pour votre compte {{ Platform.Name }}. Vos anciens codes de récupération ne fonctionnent plus.{% when "authenticator-replaced" %}L''application d''authentification associée à votre compte {{ Platform.Name }} vient d''être remplacée. Les codes de votre ancienne application ne fonctionnent plus.{% when "reset-by-administrator" %}Un administrateur vient de réinitialiser l''authentification à deux facteurs de votre compte {{ Platform.Name }}. Les codes de votre ancienne application d''authentification et vos anciens codes de récupération ne fonctionnent plus. Configurez de nouveau l''authentification à deux facteurs depuis vos paramètres de sécurité.{% when "email-code-enabled" %}La connexion à votre compte {{ Platform.Name }} demande désormais, après votre mot de passe, un code que nous envoyons à cette adresse. Si une application d''authentification était associée à votre compte, elle ne l''est plus et ses codes ne fonctionnent plus.{% when "email-code-disabled" %}La connexion à votre compte {{ Platform.Name }} ne demande plus de code envoyé à votre adresse e-mail.{% when "authenticator-replaced-email-code" %}Une application d''authentification vient d''être associée à votre compte {{ Platform.Name }} à la place des codes de connexion par e-mail. La connexion demande désormais un code de cette application ; les codes envoyés par e-mail et vos anciens codes de récupération ne fonctionnent plus.{% else %}Les paramètres d''authentification à deux facteurs de votre compte {{ Platform.Name }} viennent d''être modifiés.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Détails de la modification</p>
    <p class="notice-text">Date : {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Appareil : {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">Si vous n''avez ni fait ni demandé cette modification, quelqu''un d''autre pourrait se connecter à votre place. Changez votre mot de passe immédiatement et vérifiez vos paramètres de sécurité. Si vous ne pouvez plus vous connecter, contactez votre administrateur.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0021-000000000005', '43000000-0000-0000-0002-000000000021', N'zh', N'您账户的双重认证已更改',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}双重认证已开启{% when "disabled" %}双重认证已关闭{% when "recovery-codes-regenerated" %}已生成新的恢复代码{% when "authenticator-replaced" %}您的验证器应用已更换{% when "reset-by-administrator" %}管理员已重置您的双重认证{% when "email-code-enabled" %}已开启邮件登录验证码{% when "email-code-disabled" %}已关闭邮件登录验证码{% when "authenticator-replaced-email-code" %}身份验证器应用已取代您的邮件验证码{% else %}您的双重认证已更改{% endcase %}</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}您的 {{ Platform.Name }} 账户刚刚开启了双重认证。今后登录时，除密码外还需要输入验证器应用中的代码。{% when "disabled" %}您的 {{ Platform.Name }} 账户刚刚关闭了双重认证。今后登录时不再需要验证器应用中的代码。{% when "recovery-codes-regenerated" %}您的 {{ Platform.Name }} 账户刚刚生成了新的恢复代码。之前的恢复代码已失效。{% when "authenticator-replaced" %}与您的 {{ Platform.Name }} 账户关联的验证器应用刚刚被更换。之前应用中的代码已失效。{% when "reset-by-administrator" %}管理员刚刚重置了您 {{ Platform.Name }} 账户的双重认证。之前验证器应用中的代码和旧的恢复代码均已失效。请在安全设置中重新设置双重认证。{% when "email-code-enabled" %}今后登录您的 {{ Platform.Name }} 账户时，输入密码后还需要输入我们发送到此邮箱的验证码。如果您的账户之前关联了验证器应用，该应用已解除关联，其代码已失效。{% when "email-code-disabled" %}今后登录您的 {{ Platform.Name }} 账户时，不再需要发送到您邮箱的验证码。{% when "authenticator-replaced-email-code" %}您的 {{ Platform.Name }} 账户刚刚绑定了身份验证器应用，取代了邮件登录验证码。现在登录需要输入该应用中的验证码；通过邮件发送的验证码和您之前的恢复码均已失效。{% else %}您的 {{ Platform.Name }} 账户的双重认证设置刚刚被更改。{% endcase %}</p>
<div class="notice">
    <p class="notice-title">更改详情</p>
    <p class="notice-text">时间：{{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />设备：{{ DeviceName }}{% endif %}</p>
</div>
<p class="message">如果此更改不是您本人进行或申请的，其他人可能能够以您的身份登录。请立即修改密码并检查安全设置。如果您已无法登录，请联系管理员。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0021-000000000006', '43000000-0000-0000-0002-000000000021', N'ur', N'آپ کے اکاؤنٹ کی دو مرحلہ توثیق تبدیل ہو گئی',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}دو مرحلہ توثیق فعال کر دی گئی{% when "disabled" %}دو مرحلہ توثیق غیر فعال کر دی گئی{% when "recovery-codes-regenerated" %}نئے ریکوری کوڈ بنائے گئے{% when "authenticator-replaced" %}آپ کی تصدیقی ایپ تبدیل کر دی گئی{% when "reset-by-administrator" %}ایک منتظم نے آپ کی دو مرحلہ توثیق ری سیٹ کر دی{% when "email-code-enabled" %}ای میل کے ذریعے سائن اِن کوڈ فعال کر دیے گئے{% when "email-code-disabled" %}ای میل کے ذریعے سائن اِن کوڈ غیر فعال کر دیے گئے{% when "authenticator-replaced-email-code" %}ایک تصدیقی ایپ نے آپ کے ای میل کوڈز کی جگہ لے لی{% else %}آپ کی دو مرحلہ توثیق تبدیل ہو گئی{% endcase %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}آپ کے {{ Platform.Name }} اکاؤنٹ پر ابھی دو مرحلہ توثیق فعال کی گئی ہے۔ اب سائن اِن کرتے وقت پاس ورڈ کے ساتھ آپ کی تصدیقی ایپ کا کوڈ بھی مانگا جائے گا۔{% when "disabled" %}آپ کے {{ Platform.Name }} اکاؤنٹ پر ابھی دو مرحلہ توثیق غیر فعال کی گئی ہے۔ اب سائن اِن کرتے وقت تصدیقی ایپ کا کوڈ نہیں مانگا جائے گا۔{% when "recovery-codes-regenerated" %}آپ کے {{ Platform.Name }} اکاؤنٹ کے لیے ابھی نئے ریکوری کوڈ بنائے گئے ہیں۔ پچھلے ریکوری کوڈ اب کام نہیں کرتے۔{% when "authenticator-replaced" %}آپ کے {{ Platform.Name }} اکاؤنٹ سے منسلک تصدیقی ایپ ابھی تبدیل کی گئی ہے۔ پچھلی ایپ کے کوڈ اب کام نہیں کرتے۔{% when "reset-by-administrator" %}ایک منتظم نے ابھی آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق ری سیٹ کی ہے۔ پچھلی تصدیقی ایپ کے کوڈ اور پرانے ریکوری کوڈ اب کام نہیں کرتے۔ اپنی حفاظتی ترتیبات سے دو مرحلہ توثیق دوبارہ ترتیب دیں۔{% when "email-code-enabled" %}اب آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرتے وقت پاس ورڈ کے بعد ایک کوڈ مانگا جائے گا جو ہم اس پتے پر ای میل کریں گے۔ اگر آپ کے اکاؤنٹ سے کوئی تصدیقی ایپ منسلک تھی تو اب وہ منسلک نہیں، اور اس کے کوڈ اب کام نہیں کرتے۔{% when "email-code-disabled" %}اب آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرتے وقت آپ کے ای میل پر بھیجا گیا کوڈ نہیں مانگا جائے گا۔{% when "authenticator-replaced-email-code" %}آپ کے {{ Platform.Name }} اکاؤنٹ سے ای میل سائن اِن کوڈز کی جگہ ابھی ایک تصدیقی ایپ منسلک کی گئی ہے۔ اب سائن اِن کے لیے اسی ایپ کا کوڈ درکار ہے؛ ای میل سے بھیجے گئے کوڈ اور آپ کے پچھلے ریکوری کوڈ اب کام نہیں کرتے۔{% else %}آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق کی ترتیبات ابھی تبدیل کی گئی ہیں۔{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تبدیلی کی تفصیلات</p>
    <p class="notice-text">وقت: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />آلہ: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">اگر یہ تبدیلی آپ نے نہیں کی اور نہ ہی اس کی درخواست کی، تو کوئی اور آپ کی حیثیت سے سائن اِن کر سکتا ہے۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔ اگر آپ اب سائن اِن نہیں کر سکتے تو اپنے منتظم سے رابطہ کریں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0002-0021-000000000007', '43000000-0000-0000-0002-000000000021', N'fa', N'احراز هویت دومرحله‌ای حساب شما تغییر کرد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}احراز هویت دومرحله‌ای فعال شد{% when "disabled" %}احراز هویت دومرحله‌ای غیرفعال شد{% when "recovery-codes-regenerated" %}کدهای بازیابی جدید ساخته شد{% when "authenticator-replaced" %}برنامهٔ احراز هویت شما جایگزین شد{% when "reset-by-administrator" %}یک مدیر احراز هویت دومرحله‌ای شما را بازنشانی کرد{% when "email-code-enabled" %}کدهای ورود با ایمیل فعال شد{% when "email-code-disabled" %}کدهای ورود با ایمیل غیرفعال شد{% when "authenticator-replaced-email-code" %}یک برنامهٔ احراز هویت جای کدهای ایمیلی شما را گرفت{% else %}احراز هویت دومرحله‌ای شما تغییر کرد{% endcase %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}احراز هویت دومرحله‌ای برای حساب شما در {{ Platform.Name }} هم‌اکنون فعال شد. از این پس ورود، علاوه بر رمز عبور، کدی از برنامهٔ احراز هویت شما نیز می‌خواهد.{% when "disabled" %}احراز هویت دومرحله‌ای برای حساب شما در {{ Platform.Name }} هم‌اکنون غیرفعال شد. از این پس ورود دیگر کدی از برنامهٔ احراز هویت نمی‌خواهد.{% when "recovery-codes-regenerated" %}هم‌اکنون کدهای بازیابی جدیدی برای حساب شما در {{ Platform.Name }} ساخته شد. کدهای بازیابی قبلی دیگر کار نمی‌کنند.{% when "authenticator-replaced" %}برنامهٔ احراز هویت متصل به حساب شما در {{ Platform.Name }} هم‌اکنون جایگزین شد. کدهای برنامهٔ قبلی دیگر کار نمی‌کنند.{% when "reset-by-administrator" %}یک مدیر هم‌اکنون احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} را بازنشانی کرد. کدهای برنامهٔ احراز هویت قبلی و کدهای بازیابی قدیمی دیگر کار نمی‌کنند. احراز هویت دومرحله‌ای را از تنظیمات امنیتی دوباره راه‌اندازی کنید.{% when "email-code-enabled" %}از این پس ورود به حساب شما در {{ Platform.Name }}، پس از رمز عبور، کدی را می‌خواهد که به این نشانی ایمیل می‌کنیم. اگر برنامهٔ احراز هویتی به حساب شما متصل بود، دیگر متصل نیست و کدهایش کار نمی‌کنند.{% when "email-code-disabled" %}از این پس ورود به حساب شما در {{ Platform.Name }} دیگر کدی را که به ایمیل شما فرستاده می‌شود نمی‌خواهد.{% when "authenticator-replaced-email-code" %}همین حالا یک برنامهٔ احراز هویت به‌جای کدهای ورود ایمیلی به حساب شما در {{ Platform.Name }} متصل شد. اکنون ورود، کدی از همین برنامه می‌خواهد؛ کدهای ارسال‌شده با ایمیل و کدهای بازیابی قبلی شما دیگر کار نمی‌کنند.{% else %}تنظیمات احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} هم‌اکنون تغییر کرد.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">جزئیات تغییر</p>
    <p class="notice-text">زمان: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />دستگاه: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">اگر این تغییر را نه خودتان انجام داده‌اید و نه درخواستش را داده‌اید، ممکن است شخص دیگری بتواند به جای شما وارد شود. بی‌درنگ رمز عبور را تغییر دهید و تنظیمات امنیتی را بررسی کنید. اگر دیگر نمی‌توانید وارد شوید، با مدیر سیستم تماس بگیرید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');;

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0002-000000000021'
    WHERE [Id] = '42000000-0000-0000-0000-000000000021'
      AND [PublishedVersionId] = '43000000-0000-0000-0000-000000000021';

    PRINT 'Created two-factor-changed template version 2 (7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-changed template version 2 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 21, version 3: two-factor-changed, with the passkey kinds (S20)
--
-- Version 2 names eight kinds; S20 adds five. A passkey added to the account
-- ("passkey-registered"); a passkey its owner removed ("passkey-removed"); and a
-- passkey the system revoked by itself because it was added in the 72 hours before a
-- password change, a password reset (a first password set by the reset link included)
-- or an administrator's lock ("passkey-removed-password-change", "-password-reset",
-- "-admin-lock", REVIEW 150 F12). Each of those three names the passkey and when it was
-- added (PasskeyName, PasskeyAddedAt), says why, and replaces the closing advice with
-- what to do: if it was yours, add it again once signed in (or once the lock is lifted);
-- if not, someone had access, so review the security settings (or contact the
-- administrator). Version 2 would print its {% else %} wording for the five. Every other
-- word is version 2's, and the owner's own removal keeps the words it was written with.
-- Published only while version 2 is the published one, under the next free version
-- number, for the reasons version 2 gives.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000021')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0003-000000000021')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0003-000000000021', '42000000-0000-0000-0000-000000000021',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'Adds a passkey added and removed (S20)', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000021';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0003-0021-000000000001', '43000000-0000-0000-0003-000000000021', N'en', N'Two-factor authentication changed on your account',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}Two-factor authentication was turned on{% when "disabled" %}Two-factor authentication was turned off{% when "recovery-codes-regenerated" %}New recovery codes were created{% when "authenticator-replaced" %}Your authenticator app was replaced{% when "reset-by-administrator" %}An administrator reset your two-factor authentication{% when "email-code-enabled" %}Sign-in codes by email were turned on{% when "email-code-disabled" %}Sign-in codes by email were turned off{% when "authenticator-replaced-email-code" %}An authenticator app replaced your codes by email{% when "passkey-registered" %}A passkey was added to your account{% when "passkey-removed" %}A passkey was removed from your account{% when "passkey-removed-password-change" %}A passkey was removed when your password was changed{% when "passkey-removed-password-reset" %}A passkey was removed when a password was set with a reset link{% when "passkey-removed-admin-lock" %}A passkey was removed when your account was locked{% else %}Your two-factor authentication changed{% endcase %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}Two-factor authentication was just turned on for your {{ Platform.Name }} account. Signing in now asks for a code from your authenticator app as well as your password.{% when "disabled" %}Two-factor authentication was just turned off for your {{ Platform.Name }} account. Signing in no longer asks for a code from your authenticator app.{% when "recovery-codes-regenerated" %}New recovery codes were just created for your {{ Platform.Name }} account. Your previous recovery codes no longer work.{% when "authenticator-replaced" %}The authenticator app linked to your {{ Platform.Name }} account was just replaced. Codes from your previous app no longer work.{% when "reset-by-administrator" %}An administrator just reset two-factor authentication on your {{ Platform.Name }} account. Codes from your previous authenticator app and your old recovery codes no longer work. Set up two-factor authentication again from your security settings.{% if PasskeysRemoved > 0 %} The passkeys on your account were removed too and no longer sign you in: add them again once two-factor authentication is set up.{% endif %}{% when "email-code-enabled" %}Signing in to your {{ Platform.Name }} account now asks, after your password, for a code we email to this address. If an authenticator app was linked to your account, it no longer is, and its codes no longer work.{% when "email-code-disabled" %}Signing in to your {{ Platform.Name }} account no longer asks for a code sent to your email address.{% when "authenticator-replaced-email-code" %}An authenticator app was just linked to your {{ Platform.Name }} account in place of sign-in codes by email. Signing in now asks for a code from that app; codes sent by email, and your previous recovery codes, no longer work.{% when "passkey-registered" %}A passkey was just added to your {{ Platform.Name }} account. The device that holds it can now sign in to your account with its fingerprint, face or PIN, without your password.{% when "passkey-removed" %}A passkey was just removed from your {{ Platform.Name }} account. It no longer signs in, and your other sessions were signed out.{% when "passkey-removed-password-change" %}Your passkey{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %}, added {{ PasskeyAddedAt }},{% endif %} was removed from your {{ Platform.Name }} account when its password was changed. It had been added in the 72 hours before the change, and a passkey that new may belong to someone else, so it no longer signs in.{% when "passkey-removed-password-reset" %}Your passkey{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %}, added {{ PasskeyAddedAt }},{% endif %} was removed from your {{ Platform.Name }} account when a password was set for it with a reset link. It had been added in the 72 hours before the link was used, and a passkey that new may belong to someone else, so it no longer signs in.{% when "passkey-removed-admin-lock" %}Your passkey{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %}, added {{ PasskeyAddedAt }},{% endif %} was removed from your {{ Platform.Name }} account when an administrator locked it. It had been added in the 72 hours before the lock, and a passkey that new may belong to someone else, so it no longer signs in.{% else %}The two-factor authentication settings of your {{ Platform.Name }} account were just changed.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Change details</p>
    <p class="notice-text">When: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Device: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}If this passkey was yours, add it again once you are signed in. If it was not, someone had access to your account: review your security settings.{% when "passkey-removed-password-reset" %}If this passkey was yours, add it again once you are signed in. If it was not, someone had access to your account: review your security settings.{% when "passkey-removed-admin-lock" %}If this passkey was yours, add it again once the administrator lifts the lock. If it was not, someone had access to your account: contact your administrator.{% else %}If you did not make or ask for this change, someone else may be able to sign in as you. Change your password now and review your security settings. If you can no longer sign in, contact your administrator.{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0003-0021-000000000002', '43000000-0000-0000-0003-000000000021', N'ar', N'تغيّرت المصادقة الثنائية في حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}فُعّلت المصادقة الثنائية{% when "disabled" %}عُطّلت المصادقة الثنائية{% when "recovery-codes-regenerated" %}أُنشئت رموز استرداد جديدة{% when "authenticator-replaced" %}استُبدل تطبيق المصادقة{% when "reset-by-administrator" %}أعاد مسؤول ضبط المصادقة الثنائية في حسابك{% when "email-code-enabled" %}فُعّلت رموز الدخول بالبريد الإلكتروني{% when "email-code-disabled" %}عُطّلت رموز الدخول بالبريد الإلكتروني{% when "authenticator-replaced-email-code" %}حلّ تطبيق مصادقة محلّ رموز الدخول بالبريد{% when "passkey-registered" %}أُضيف مفتاح مرور إلى حسابك{% when "passkey-removed" %}أُزيل مفتاح مرور من حسابك{% when "passkey-removed-password-change" %}أُزيل مفتاح مرور حين غُيّرت كلمة المرور{% when "passkey-removed-password-reset" %}أُزيل مفتاح مرور حين ضُبطت كلمة مرور برابط إعادة التعيين{% when "passkey-removed-admin-lock" %}أُزيل مفتاح مرور حين قُفل حسابك{% else %}تغيّرت المصادقة الثنائية في حسابك{% endcase %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}فُعّلت للتوّ المصادقة الثنائية في حسابك على {{ Platform.Name }}. وأصبح تسجيل الدخول يطلب رمزًا من تطبيق المصادقة إلى جانب كلمة المرور.{% when "disabled" %}عُطّلت للتوّ المصادقة الثنائية في حسابك على {{ Platform.Name }}. ولم يعد تسجيل الدخول يطلب رمزًا من تطبيق المصادقة.{% when "recovery-codes-regenerated" %}أُنشئت للتوّ رموز استرداد جديدة لحسابك على {{ Platform.Name }}. ولم تعد رموز الاسترداد السابقة تعمل.{% when "authenticator-replaced" %}استُبدل للتوّ تطبيق المصادقة المرتبط بحسابك على {{ Platform.Name }}. ولم تعد رموز التطبيق السابق تعمل.{% when "reset-by-administrator" %}أعاد مسؤول للتوّ ضبط المصادقة الثنائية في حسابك على {{ Platform.Name }}. فلم تعد رموز تطبيق المصادقة السابق ولا رموز الاسترداد القديمة تعمل. أعد إعداد المصادقة الثنائية من إعدادات الأمان.{% if PasskeysRemoved > 0 %} وأُزيلت معها مفاتيح المرور في حسابك فلم تعد تسجّل الدخول: أضفها من جديد بعد إعداد المصادقة الثنائية.{% endif %}{% when "email-code-enabled" %}أصبح تسجيل الدخول إلى حسابك على {{ Platform.Name }} يطلب، بعد كلمة المرور، رمزًا نرسله إلى هذا العنوان. وإن كان تطبيق مصادقة مرتبطًا بحسابك فلم يعد كذلك، ولم تعد رموزه تعمل.{% when "email-code-disabled" %}لم يعد تسجيل الدخول إلى حسابك على {{ Platform.Name }} يطلب رمزًا يُرسل إلى بريدك الإلكتروني.{% when "authenticator-replaced-email-code" %}رُبط للتوّ تطبيق مصادقة بحسابك على {{ Platform.Name }} بدلًا من رموز الدخول بالبريد. فصار الدخول يطلب رمزًا من ذلك التطبيق، ولم تعد الرموز المرسَلة بالبريد تعمل، ولا رموز الاسترداد السابقة.{% when "passkey-registered" %}أُضيف للتوّ مفتاح مرور إلى حسابك على {{ Platform.Name }}. صار الجهاز الذي يحمله قادرًا على تسجيل الدخول إلى حسابك ببصمة الإصبع أو الوجه أو رمز PIN، دون كلمة المرور.{% when "passkey-removed" %}أُزيل للتوّ مفتاح مرور من حسابك على {{ Platform.Name }}. لم يعد يسجّل الدخول، وأُنهيت جلساتك الأخرى.{% when "passkey-removed-password-change" %}أُزيل مفتاح المرور{% if PasskeyName %} «{{ PasskeyName }}»{% endif %}{% if PasskeyAddedAt %}، المضاف في {{ PasskeyAddedAt }}،{% endif %} من حسابك على {{ Platform.Name }} حين غُيّرت كلمة مروره. فقد أُضيف خلال الساعات الـ72 التي سبقت التغيير، ومفتاحٌ بهذه الحداثة قد يكون لغيرك، فلم يعد يسجّل الدخول.{% when "passkey-removed-password-reset" %}أُزيل مفتاح المرور{% if PasskeyName %} «{{ PasskeyName }}»{% endif %}{% if PasskeyAddedAt %}، المضاف في {{ PasskeyAddedAt }}،{% endif %} من حسابك على {{ Platform.Name }} حين ضُبطت له كلمة مرور برابط إعادة التعيين. فقد أُضيف خلال الساعات الـ72 التي سبقت استعمال الرابط، ومفتاحٌ بهذه الحداثة قد يكون لغيرك، فلم يعد يسجّل الدخول.{% when "passkey-removed-admin-lock" %}أُزيل مفتاح المرور{% if PasskeyName %} «{{ PasskeyName }}»{% endif %}{% if PasskeyAddedAt %}، المضاف في {{ PasskeyAddedAt }}،{% endif %} من حسابك على {{ Platform.Name }} حين قفله أحد المسؤولين. فقد أُضيف خلال الساعات الـ72 التي سبقت القفل، ومفتاحٌ بهذه الحداثة قد يكون لغيرك، فلم يعد يسجّل الدخول.{% else %}تغيّرت للتوّ إعدادات المصادقة الثنائية في حسابك على {{ Platform.Name }}.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تفاصيل التغيير</p>
    <p class="notice-text">الوقت: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />الجهاز: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}إن كان هذا المفتاح لك، فأضفه من جديد بعد تسجيل الدخول. وإن لم يكن لك، فقد وصل أحدهم إلى حسابك: راجع إعدادات الأمان.{% when "passkey-removed-password-reset" %}إن كان هذا المفتاح لك، فأضفه من جديد بعد تسجيل الدخول. وإن لم يكن لك، فقد وصل أحدهم إلى حسابك: راجع إعدادات الأمان.{% when "passkey-removed-admin-lock" %}إن كان هذا المفتاح لك، فأضفه من جديد بعد أن يرفع المسؤول القفل. وإن لم يكن لك، فقد وصل أحدهم إلى حسابك: تواصل مع المسؤول.{% else %}إن لم تُجرِ هذا التغيير ولم تطلبه، فقد يستطيع غيرك الدخول باسمك. غيّر كلمة المرور الآن وراجع إعدادات الأمان. وإن لم تعد تستطيع الدخول، فتواصل مع المسؤول.{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0003-0021-000000000003', '43000000-0000-0000-0003-000000000021', N'tr', N'Hesabınızda iki adımlı doğrulama değişti',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}İki adımlı doğrulama açıldı{% when "disabled" %}İki adımlı doğrulama kapatıldı{% when "recovery-codes-regenerated" %}Yeni kurtarma kodları oluşturuldu{% when "authenticator-replaced" %}Doğrulayıcı uygulamanız değiştirildi{% when "reset-by-administrator" %}Bir yönetici iki adımlı doğrulamanızı sıfırladı{% when "email-code-enabled" %}E-postayla giriş kodları açıldı{% when "email-code-disabled" %}E-postayla giriş kodları kapatıldı{% when "authenticator-replaced-email-code" %}E-postayla giriş kodlarınızın yerini bir kimlik doğrulama uygulaması aldı{% when "passkey-registered" %}Hesabınıza bir geçiş anahtarı eklendi{% when "passkey-removed" %}Hesabınızdan bir geçiş anahtarı kaldırıldı{% when "passkey-removed-password-change" %}Parolanız değiştirildiğinde bir geçiş anahtarı kaldırıldı{% when "passkey-removed-password-reset" %}Sıfırlama bağlantısıyla parola belirlendiğinde bir geçiş anahtarı kaldırıldı{% when "passkey-removed-admin-lock" %}Hesabınız kilitlendiğinde bir geçiş anahtarı kaldırıldı{% else %}İki adımlı doğrulamanız değişti{% endcase %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}{{ Platform.Name }} hesabınızda iki adımlı doğrulama az önce açıldı. Giriş yaparken artık parolanızın yanı sıra doğrulayıcı uygulamanızdan bir kod da istenecek.{% when "disabled" %}{{ Platform.Name }} hesabınızda iki adımlı doğrulama az önce kapatıldı. Giriş yaparken artık doğrulayıcı uygulamanızdan kod istenmeyecek.{% when "recovery-codes-regenerated" %}{{ Platform.Name }} hesabınız için az önce yeni kurtarma kodları oluşturuldu. Önceki kurtarma kodlarınız artık çalışmıyor.{% when "authenticator-replaced" %}{{ Platform.Name }} hesabınıza bağlı doğrulayıcı uygulama az önce değiştirildi. Önceki uygulamanızdaki kodlar artık çalışmıyor.{% when "reset-by-administrator" %}Bir yönetici {{ Platform.Name }} hesabınızdaki iki adımlı doğrulamayı az önce sıfırladı. Önceki doğrulayıcı uygulamanızdaki kodlar ve eski kurtarma kodlarınız artık çalışmıyor. İki adımlı doğrulamayı güvenlik ayarlarınızdan yeniden kurun.{% if PasskeysRemoved > 0 %} Hesabınızdaki geçiş anahtarları da kaldırıldı ve artık giriş yapamaz: iki adımlı doğrulamayı kurduktan sonra bunları yeniden ekleyin.{% endif %}{% when "email-code-enabled" %}{{ Platform.Name }} hesabınızda oturum açarken artık parolanızdan sonra bu adrese e-postayla gönderdiğimiz bir kod istenecek. Hesabınıza bağlı bir doğrulayıcı uygulama varsa artık bağlı değil ve kodları çalışmıyor.{% when "email-code-disabled" %}{{ Platform.Name }} hesabınızda oturum açarken artık e-posta adresinize gönderilen bir kod istenmeyecek.{% when "authenticator-replaced-email-code" %}{{ Platform.Name }} hesabınıza, e-postayla giriş kodlarının yerine az önce bir kimlik doğrulama uygulaması bağlandı. Giriş artık bu uygulamadan bir kod istiyor; e-postayla gönderilen kodlar ve önceki kurtarma kodlarınız artık çalışmıyor.{% when "passkey-registered" %}{{ Platform.Name }} hesabınıza az önce bir geçiş anahtarı eklendi. Onu taşıyan cihaz artık parmak izi, yüz veya PIN ile, parolanız olmadan hesabınıza giriş yapabilir.{% when "passkey-removed" %}{{ Platform.Name }} hesabınızdan az önce bir geçiş anahtarı kaldırıldı. Artık giriş yapamaz ve diğer oturumlarınız kapatıldı.{% when "passkey-removed-password-change" %}Geçiş anahtarınız{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %} ({{ PasskeyAddedAt }} tarihinde eklenmişti){% endif %}, {{ Platform.Name }} hesabınızın parolası değiştirildiğinde hesabınızdan kaldırıldı. Değişiklikten önceki 72 saat içinde eklenmişti ve bu kadar yeni bir geçiş anahtarı başka birine ait olabilir; bu yüzden artık giriş yapamaz.{% when "passkey-removed-password-reset" %}Geçiş anahtarınız{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %} ({{ PasskeyAddedAt }} tarihinde eklenmişti){% endif %}, {{ Platform.Name }} hesabınıza sıfırlama bağlantısıyla parola belirlendiğinde hesabınızdan kaldırıldı. Bağlantı kullanılmadan önceki 72 saat içinde eklenmişti ve bu kadar yeni bir geçiş anahtarı başka birine ait olabilir; bu yüzden artık giriş yapamaz.{% when "passkey-removed-admin-lock" %}Geçiş anahtarınız{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %} ({{ PasskeyAddedAt }} tarihinde eklenmişti){% endif %}, bir yönetici {{ Platform.Name }} hesabınızı kilitlediğinde hesabınızdan kaldırıldı. Kilitlemeden önceki 72 saat içinde eklenmişti ve bu kadar yeni bir geçiş anahtarı başka birine ait olabilir; bu yüzden artık giriş yapamaz.{% else %}{{ Platform.Name }} hesabınızın iki adımlı doğrulama ayarları az önce değiştirildi.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Değişiklik ayrıntıları</p>
    <p class="notice-text">Zaman: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Cihaz: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}Bu geçiş anahtarı sizinse, giriş yaptıktan sonra yeniden ekleyin. Sizin değilse, biri hesabınıza erişmiş: güvenlik ayarlarınızı gözden geçirin.{% when "passkey-removed-password-reset" %}Bu geçiş anahtarı sizinse, giriş yaptıktan sonra yeniden ekleyin. Sizin değilse, biri hesabınıza erişmiş: güvenlik ayarlarınızı gözden geçirin.{% when "passkey-removed-admin-lock" %}Bu geçiş anahtarı sizinse, yönetici kilidi kaldırdıktan sonra yeniden ekleyin. Sizin değilse, biri hesabınıza erişmiş: yöneticinize başvurun.{% else %}Bu değişikliği siz yapmadıysanız ve talep de etmediyseniz, başka biri sizin adınıza giriş yapabilir. Parolanızı hemen değiştirin ve güvenlik ayarlarınızı gözden geçirin. Artık giriş yapamıyorsanız yöneticinize başvurun.{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarını gözden geçir</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0003-0021-000000000004', '43000000-0000-0000-0003-000000000021', N'fr', N'L''authentification à deux facteurs de votre compte a changé',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}L''authentification à deux facteurs a été activée{% when "disabled" %}L''authentification à deux facteurs a été désactivée{% when "recovery-codes-regenerated" %}De nouveaux codes de récupération ont été créés{% when "authenticator-replaced" %}Votre application d''authentification a été remplacée{% when "reset-by-administrator" %}Un administrateur a réinitialisé votre authentification à deux facteurs{% when "email-code-enabled" %}Les codes de connexion par e-mail ont été activés{% when "email-code-disabled" %}Les codes de connexion par e-mail ont été désactivés{% when "authenticator-replaced-email-code" %}Une application d''authentification a remplacé vos codes par e-mail{% when "passkey-registered" %}Une clé d''accès a été ajoutée à votre compte{% when "passkey-removed" %}Une clé d''accès a été supprimée de votre compte{% when "passkey-removed-password-change" %}Une clé d''accès a été supprimée lors du changement de votre mot de passe{% when "passkey-removed-password-reset" %}Une clé d''accès a été supprimée lorsqu''un mot de passe a été défini avec un lien de réinitialisation{% when "passkey-removed-admin-lock" %}Une clé d''accès a été supprimée lors du verrouillage de votre compte{% else %}Votre authentification à deux facteurs a changé{% endcase %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}L''authentification à deux facteurs vient d''être activée sur votre compte {{ Platform.Name }}. La connexion demande désormais un code de votre application d''authentification en plus de votre mot de passe.{% when "disabled" %}L''authentification à deux facteurs vient d''être désactivée sur votre compte {{ Platform.Name }}. La connexion ne demande plus de code de votre application d''authentification.{% when "recovery-codes-regenerated" %}De nouveaux codes de récupération viennent d''être créés pour votre compte {{ Platform.Name }}. Vos anciens codes de récupération ne fonctionnent plus.{% when "authenticator-replaced" %}L''application d''authentification associée à votre compte {{ Platform.Name }} vient d''être remplacée. Les codes de votre ancienne application ne fonctionnent plus.{% when "reset-by-administrator" %}Un administrateur vient de réinitialiser l''authentification à deux facteurs de votre compte {{ Platform.Name }}. Les codes de votre ancienne application d''authentification et vos anciens codes de récupération ne fonctionnent plus. Configurez de nouveau l''authentification à deux facteurs depuis vos paramètres de sécurité.{% if PasskeysRemoved > 0 %} Les clés d''accès de votre compte ont aussi été supprimées et ne permettent plus de se connecter : ajoutez-les de nouveau une fois l''authentification à deux facteurs configurée.{% endif %}{% when "email-code-enabled" %}La connexion à votre compte {{ Platform.Name }} demande désormais, après votre mot de passe, un code que nous envoyons à cette adresse. Si une application d''authentification était associée à votre compte, elle ne l''est plus et ses codes ne fonctionnent plus.{% when "email-code-disabled" %}La connexion à votre compte {{ Platform.Name }} ne demande plus de code envoyé à votre adresse e-mail.{% when "authenticator-replaced-email-code" %}Une application d''authentification vient d''être associée à votre compte {{ Platform.Name }} à la place des codes de connexion par e-mail. La connexion demande désormais un code de cette application ; les codes envoyés par e-mail et vos anciens codes de récupération ne fonctionnent plus.{% when "passkey-registered" %}Une clé d''accès vient d''être ajoutée à votre compte {{ Platform.Name }}. L''appareil qui la détient peut désormais se connecter à votre compte avec son empreinte, son visage ou son code PIN, sans votre mot de passe.{% when "passkey-removed" %}Une clé d''accès vient d''être supprimée de votre compte {{ Platform.Name }}. Elle ne permet plus de se connecter, et vos autres sessions ont été fermées.{% when "passkey-removed-password-change" %}Votre clé d''accès{% if PasskeyName %} « {{ PasskeyName }} »{% endif %}{% if PasskeyAddedAt %}, ajoutée le {{ PasskeyAddedAt }},{% endif %} a été supprimée de votre compte {{ Platform.Name }} lors du changement de son mot de passe. Elle avait été ajoutée dans les 72 heures précédant ce changement, et une clé d''accès aussi récente peut appartenir à quelqu''un d''autre : elle ne permet donc plus de se connecter.{% when "passkey-removed-password-reset" %}Votre clé d''accès{% if PasskeyName %} « {{ PasskeyName }} »{% endif %}{% if PasskeyAddedAt %}, ajoutée le {{ PasskeyAddedAt }},{% endif %} a été supprimée de votre compte {{ Platform.Name }} lorsqu''un mot de passe y a été défini avec un lien de réinitialisation. Elle avait été ajoutée dans les 72 heures précédant l''utilisation de ce lien, et une clé d''accès aussi récente peut appartenir à quelqu''un d''autre : elle ne permet donc plus de se connecter.{% when "passkey-removed-admin-lock" %}Votre clé d''accès{% if PasskeyName %} « {{ PasskeyName }} »{% endif %}{% if PasskeyAddedAt %}, ajoutée le {{ PasskeyAddedAt }},{% endif %} a été supprimée de votre compte {{ Platform.Name }} lorsqu''un administrateur l''a verrouillé. Elle avait été ajoutée dans les 72 heures précédant ce verrouillage, et une clé d''accès aussi récente peut appartenir à quelqu''un d''autre : elle ne permet donc plus de se connecter.{% else %}Les paramètres d''authentification à deux facteurs de votre compte {{ Platform.Name }} viennent d''être modifiés.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Détails de la modification</p>
    <p class="notice-text">Date : {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />Appareil : {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}Si cette clé d''accès était la vôtre, ajoutez-la de nouveau une fois connecté. Sinon, quelqu''un a eu accès à votre compte : vérifiez vos paramètres de sécurité.{% when "passkey-removed-password-reset" %}Si cette clé d''accès était la vôtre, ajoutez-la de nouveau une fois connecté. Sinon, quelqu''un a eu accès à votre compte : vérifiez vos paramètres de sécurité.{% when "passkey-removed-admin-lock" %}Si cette clé d''accès était la vôtre, ajoutez-la de nouveau une fois le verrouillage levé par l''administrateur. Sinon, quelqu''un a eu accès à votre compte : contactez votre administrateur.{% else %}Si vous n''avez ni fait ni demandé cette modification, quelqu''un d''autre pourrait se connecter à votre place. Changez votre mot de passe immédiatement et vérifiez vos paramètres de sécurité. Si vous ne pouvez plus vous connecter, contactez votre administrateur.{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0003-0021-000000000005', '43000000-0000-0000-0003-000000000021', N'zh', N'您账户的双重认证已更改',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}双重认证已开启{% when "disabled" %}双重认证已关闭{% when "recovery-codes-regenerated" %}已生成新的恢复代码{% when "authenticator-replaced" %}您的验证器应用已更换{% when "reset-by-administrator" %}管理员已重置您的双重认证{% when "email-code-enabled" %}已开启邮件登录验证码{% when "email-code-disabled" %}已关闭邮件登录验证码{% when "authenticator-replaced-email-code" %}身份验证器应用已取代您的邮件验证码{% when "passkey-registered" %}您的账户添加了一个通行密钥{% when "passkey-removed" %}您的账户移除了一个通行密钥{% when "passkey-removed-password-change" %}修改密码时移除了一个通行密钥{% when "passkey-removed-password-reset" %}通过重置链接设置密码时移除了一个通行密钥{% when "passkey-removed-admin-lock" %}账户被锁定时移除了一个通行密钥{% else %}您的双重认证已更改{% endcase %}</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}您的 {{ Platform.Name }} 账户刚刚开启了双重认证。今后登录时，除密码外还需要输入验证器应用中的代码。{% when "disabled" %}您的 {{ Platform.Name }} 账户刚刚关闭了双重认证。今后登录时不再需要验证器应用中的代码。{% when "recovery-codes-regenerated" %}您的 {{ Platform.Name }} 账户刚刚生成了新的恢复代码。之前的恢复代码已失效。{% when "authenticator-replaced" %}与您的 {{ Platform.Name }} 账户关联的验证器应用刚刚被更换。之前应用中的代码已失效。{% when "reset-by-administrator" %}管理员刚刚重置了您 {{ Platform.Name }} 账户的双重认证。之前验证器应用中的代码和旧的恢复代码均已失效。请在安全设置中重新设置双重认证。{% if PasskeysRemoved > 0 %}您账户中的通行密钥也已一并移除，无法再用于登录：请在设置双重认证后重新添加。{% endif %}{% when "email-code-enabled" %}今后登录您的 {{ Platform.Name }} 账户时，输入密码后还需要输入我们发送到此邮箱的验证码。如果您的账户之前关联了验证器应用，该应用已解除关联，其代码已失效。{% when "email-code-disabled" %}今后登录您的 {{ Platform.Name }} 账户时，不再需要发送到您邮箱的验证码。{% when "authenticator-replaced-email-code" %}您的 {{ Platform.Name }} 账户刚刚绑定了身份验证器应用，取代了邮件登录验证码。现在登录需要输入该应用中的验证码；通过邮件发送的验证码和您之前的恢复码均已失效。{% when "passkey-registered" %}您的 {{ Platform.Name }} 账户刚刚添加了一个通行密钥。持有它的设备现在可以通过指纹、面容或 PIN 登录您的账户，无需密码。{% when "passkey-removed" %}您的 {{ Platform.Name }} 账户刚刚移除了一个通行密钥。它已无法再登录，您的其他会话也已退出。{% when "passkey-removed-password-change" %}您{% if PasskeyAddedAt %}于 {{ PasskeyAddedAt }} 添加{% endif %}的通行密钥{% if PasskeyName %}“{{ PasskeyName }}”{% endif %}，已在您的 {{ Platform.Name }} 账户修改密码时被移除。它是在此次修改前的 72 小时内添加的，如此新的通行密钥可能属于他人，因此它已无法再登录。{% when "passkey-removed-password-reset" %}您{% if PasskeyAddedAt %}于 {{ PasskeyAddedAt }} 添加{% endif %}的通行密钥{% if PasskeyName %}“{{ PasskeyName }}”{% endif %}，已在通过重置链接为您的 {{ Platform.Name }} 账户设置密码时被移除。它是在使用该链接前的 72 小时内添加的，如此新的通行密钥可能属于他人，因此它已无法再登录。{% when "passkey-removed-admin-lock" %}您{% if PasskeyAddedAt %}于 {{ PasskeyAddedAt }} 添加{% endif %}的通行密钥{% if PasskeyName %}“{{ PasskeyName }}”{% endif %}，已在管理员锁定您的 {{ Platform.Name }} 账户时被移除。它是在锁定前的 72 小时内添加的，如此新的通行密钥可能属于他人，因此它已无法再登录。{% else %}您的 {{ Platform.Name }} 账户的双重认证设置刚刚被更改。{% endcase %}</p>
<div class="notice">
    <p class="notice-title">更改详情</p>
    <p class="notice-text">时间：{{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />设备：{{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}如果这个通行密钥是您的，请在登录后重新添加。如果不是，说明有人曾进入您的账户：请检查安全设置。{% when "passkey-removed-password-reset" %}如果这个通行密钥是您的，请在登录后重新添加。如果不是，说明有人曾进入您的账户：请检查安全设置。{% when "passkey-removed-admin-lock" %}如果这个通行密钥是您的，请在管理员解除锁定后重新添加。如果不是，说明有人曾进入您的账户：请联系管理员。{% else %}如果此更改不是您本人进行或申请的，其他人可能能够以您的身份登录。请立即修改密码并检查安全设置。如果您已无法登录，请联系管理员。{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查安全设置</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0003-0021-000000000006', '43000000-0000-0000-0003-000000000021', N'ur', N'آپ کے اکاؤنٹ کی دو مرحلہ توثیق تبدیل ہو گئی',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}دو مرحلہ توثیق فعال کر دی گئی{% when "disabled" %}دو مرحلہ توثیق غیر فعال کر دی گئی{% when "recovery-codes-regenerated" %}نئے ریکوری کوڈ بنائے گئے{% when "authenticator-replaced" %}آپ کی تصدیقی ایپ تبدیل کر دی گئی{% when "reset-by-administrator" %}ایک منتظم نے آپ کی دو مرحلہ توثیق ری سیٹ کر دی{% when "email-code-enabled" %}ای میل کے ذریعے سائن اِن کوڈ فعال کر دیے گئے{% when "email-code-disabled" %}ای میل کے ذریعے سائن اِن کوڈ غیر فعال کر دیے گئے{% when "authenticator-replaced-email-code" %}ایک تصدیقی ایپ نے آپ کے ای میل کوڈز کی جگہ لے لی{% when "passkey-registered" %}آپ کے اکاؤنٹ میں ایک پاس کی شامل کی گئی{% when "passkey-removed" %}آپ کے اکاؤنٹ سے ایک پاس کی ہٹا دی گئی{% when "passkey-removed-password-change" %}پاس ورڈ تبدیل ہونے پر ایک پاس کی ہٹا دی گئی{% when "passkey-removed-password-reset" %}ری سیٹ لنک سے پاس ورڈ مقرر ہونے پر ایک پاس کی ہٹا دی گئی{% when "passkey-removed-admin-lock" %}اکاؤنٹ مقفل ہونے پر ایک پاس کی ہٹا دی گئی{% else %}آپ کی دو مرحلہ توثیق تبدیل ہو گئی{% endcase %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}آپ کے {{ Platform.Name }} اکاؤنٹ پر ابھی دو مرحلہ توثیق فعال کی گئی ہے۔ اب سائن اِن کرتے وقت پاس ورڈ کے ساتھ آپ کی تصدیقی ایپ کا کوڈ بھی مانگا جائے گا۔{% when "disabled" %}آپ کے {{ Platform.Name }} اکاؤنٹ پر ابھی دو مرحلہ توثیق غیر فعال کی گئی ہے۔ اب سائن اِن کرتے وقت تصدیقی ایپ کا کوڈ نہیں مانگا جائے گا۔{% when "recovery-codes-regenerated" %}آپ کے {{ Platform.Name }} اکاؤنٹ کے لیے ابھی نئے ریکوری کوڈ بنائے گئے ہیں۔ پچھلے ریکوری کوڈ اب کام نہیں کرتے۔{% when "authenticator-replaced" %}آپ کے {{ Platform.Name }} اکاؤنٹ سے منسلک تصدیقی ایپ ابھی تبدیل کی گئی ہے۔ پچھلی ایپ کے کوڈ اب کام نہیں کرتے۔{% when "reset-by-administrator" %}ایک منتظم نے ابھی آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق ری سیٹ کی ہے۔ پچھلی تصدیقی ایپ کے کوڈ اور پرانے ریکوری کوڈ اب کام نہیں کرتے۔ اپنی حفاظتی ترتیبات سے دو مرحلہ توثیق دوبارہ ترتیب دیں۔{% if PasskeysRemoved > 0 %} آپ کے اکاؤنٹ کی پاس کیز بھی ہٹا دی گئیں اور اب ان سے سائن اِن نہیں ہوتا: دو مرحلہ توثیق ترتیب دینے کے بعد انہیں دوبارہ شامل کریں۔{% endif %}{% when "email-code-enabled" %}اب آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرتے وقت پاس ورڈ کے بعد ایک کوڈ مانگا جائے گا جو ہم اس پتے پر ای میل کریں گے۔ اگر آپ کے اکاؤنٹ سے کوئی تصدیقی ایپ منسلک تھی تو اب وہ منسلک نہیں، اور اس کے کوڈ اب کام نہیں کرتے۔{% when "email-code-disabled" %}اب آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرتے وقت آپ کے ای میل پر بھیجا گیا کوڈ نہیں مانگا جائے گا۔{% when "authenticator-replaced-email-code" %}آپ کے {{ Platform.Name }} اکاؤنٹ سے ای میل سائن اِن کوڈز کی جگہ ابھی ایک تصدیقی ایپ منسلک کی گئی ہے۔ اب سائن اِن کے لیے اسی ایپ کا کوڈ درکار ہے؛ ای میل سے بھیجے گئے کوڈ اور آپ کے پچھلے ریکوری کوڈ اب کام نہیں کرتے۔{% when "passkey-registered" %}آپ کے {{ Platform.Name }} اکاؤنٹ میں ابھی ایک پاس کی شامل کی گئی ہے۔ جس آلے میں یہ موجود ہے وہ اب فنگر پرنٹ، چہرے یا PIN سے، پاس ورڈ کے بغیر، آپ کے اکاؤنٹ میں سائن اِن کر سکتا ہے۔{% when "passkey-removed" %}آپ کے {{ Platform.Name }} اکاؤنٹ سے ابھی ایک پاس کی ہٹا دی گئی ہے۔ اب یہ سائن اِن نہیں کر سکتی، اور آپ کے دوسرے سیشن ختم کر دیے گئے ہیں۔{% when "passkey-removed-password-change" %}آپ کی پاس کی{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %}، جو {{ PasskeyAddedAt }} کو شامل کی گئی تھی،{% endif %} آپ کے {{ Platform.Name }} اکاؤنٹ کا پاس ورڈ تبدیل ہونے پر ہٹا دی گئی۔ یہ اس تبدیلی سے پہلے کے 72 گھنٹوں میں شامل کی گئی تھی، اور اتنی نئی پاس کی کسی اور کی ہو سکتی ہے، اس لیے اب یہ سائن اِن نہیں کر سکتی۔{% when "passkey-removed-password-reset" %}آپ کی پاس کی{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %}، جو {{ PasskeyAddedAt }} کو شامل کی گئی تھی،{% endif %} آپ کے {{ Platform.Name }} اکاؤنٹ پر ری سیٹ لنک سے پاس ورڈ مقرر ہونے پر ہٹا دی گئی۔ یہ لنک استعمال ہونے سے پہلے کے 72 گھنٹوں میں شامل کی گئی تھی، اور اتنی نئی پاس کی کسی اور کی ہو سکتی ہے، اس لیے اب یہ سائن اِن نہیں کر سکتی۔{% when "passkey-removed-admin-lock" %}آپ کی پاس کی{% if PasskeyName %} “{{ PasskeyName }}”{% endif %}{% if PasskeyAddedAt %}، جو {{ PasskeyAddedAt }} کو شامل کی گئی تھی،{% endif %} اس وقت ہٹا دی گئی جب ایک منتظم نے آپ کا {{ Platform.Name }} اکاؤنٹ مقفل کیا۔ یہ مقفل کیے جانے سے پہلے کے 72 گھنٹوں میں شامل کی گئی تھی، اور اتنی نئی پاس کی کسی اور کی ہو سکتی ہے، اس لیے اب یہ سائن اِن نہیں کر سکتی۔{% else %}آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق کی ترتیبات ابھی تبدیل کی گئی ہیں۔{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تبدیلی کی تفصیلات</p>
    <p class="notice-text">وقت: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />آلہ: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}اگر یہ پاس کی آپ کی تھی تو سائن اِن کرنے کے بعد اسے دوبارہ شامل کریں۔ اگر نہیں تھی تو کسی کو آپ کے اکاؤنٹ تک رسائی ملی تھی: اپنی حفاظتی ترتیبات کا جائزہ لیں۔{% when "passkey-removed-password-reset" %}اگر یہ پاس کی آپ کی تھی تو سائن اِن کرنے کے بعد اسے دوبارہ شامل کریں۔ اگر نہیں تھی تو کسی کو آپ کے اکاؤنٹ تک رسائی ملی تھی: اپنی حفاظتی ترتیبات کا جائزہ لیں۔{% when "passkey-removed-admin-lock" %}اگر یہ پاس کی آپ کی تھی تو منتظم کے قفل ہٹانے کے بعد اسے دوبارہ شامل کریں۔ اگر نہیں تھی تو کسی کو آپ کے اکاؤنٹ تک رسائی ملی تھی: اپنے منتظم سے رابطہ کریں۔{% else %}اگر یہ تبدیلی آپ نے نہیں کی اور نہ ہی اس کی درخواست کی، تو کوئی اور آپ کی حیثیت سے سائن اِن کر سکتا ہے۔ فوراً پاس ورڈ تبدیل کریں اور حفاظتی ترتیبات کا جائزہ لیں۔ اگر آپ اب سائن اِن نہیں کر سکتے تو اپنے منتظم سے رابطہ کریں۔{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">حفاظتی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0003-0021-000000000007', '43000000-0000-0000-0003-000000000021', N'fa', N'احراز هویت دومرحله‌ای حساب شما تغییر کرد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% case ChangeKind %}{% when "enabled" %}احراز هویت دومرحله‌ای فعال شد{% when "disabled" %}احراز هویت دومرحله‌ای غیرفعال شد{% when "recovery-codes-regenerated" %}کدهای بازیابی جدید ساخته شد{% when "authenticator-replaced" %}برنامهٔ احراز هویت شما جایگزین شد{% when "reset-by-administrator" %}یک مدیر احراز هویت دومرحله‌ای شما را بازنشانی کرد{% when "email-code-enabled" %}کدهای ورود با ایمیل فعال شد{% when "email-code-disabled" %}کدهای ورود با ایمیل غیرفعال شد{% when "authenticator-replaced-email-code" %}یک برنامهٔ احراز هویت جای کدهای ایمیلی شما را گرفت{% when "passkey-registered" %}یک کلید عبور به حساب شما افزوده شد{% when "passkey-removed" %}یک کلید عبور از حساب شما حذف شد{% when "passkey-removed-password-change" %}هنگام تغییر رمز عبور، یک کلید عبور حذف شد{% when "passkey-removed-password-reset" %}هنگام تعیین رمز عبور با پیوند بازنشانی، یک کلید عبور حذف شد{% when "passkey-removed-admin-lock" %}هنگام قفل شدن حساب، یک کلید عبور حذف شد{% else %}احراز هویت دومرحله‌ای شما تغییر کرد{% endcase %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% case ChangeKind %}{% when "enabled" %}احراز هویت دومرحله‌ای برای حساب شما در {{ Platform.Name }} هم‌اکنون فعال شد. از این پس ورود، علاوه بر رمز عبور، کدی از برنامهٔ احراز هویت شما نیز می‌خواهد.{% when "disabled" %}احراز هویت دومرحله‌ای برای حساب شما در {{ Platform.Name }} هم‌اکنون غیرفعال شد. از این پس ورود دیگر کدی از برنامهٔ احراز هویت نمی‌خواهد.{% when "recovery-codes-regenerated" %}هم‌اکنون کدهای بازیابی جدیدی برای حساب شما در {{ Platform.Name }} ساخته شد. کدهای بازیابی قبلی دیگر کار نمی‌کنند.{% when "authenticator-replaced" %}برنامهٔ احراز هویت متصل به حساب شما در {{ Platform.Name }} هم‌اکنون جایگزین شد. کدهای برنامهٔ قبلی دیگر کار نمی‌کنند.{% when "reset-by-administrator" %}یک مدیر هم‌اکنون احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} را بازنشانی کرد. کدهای برنامهٔ احراز هویت قبلی و کدهای بازیابی قدیمی دیگر کار نمی‌کنند. احراز هویت دومرحله‌ای را از تنظیمات امنیتی دوباره راه‌اندازی کنید.{% if PasskeysRemoved > 0 %} کلیدهای عبور حساب شما هم حذف شدند و دیگر با آن‌ها نمی‌توان وارد شد: پس از راه‌اندازی احراز هویت دومرحله‌ای، آن‌ها را دوباره بیفزایید.{% endif %}{% when "email-code-enabled" %}از این پس ورود به حساب شما در {{ Platform.Name }}، پس از رمز عبور، کدی را می‌خواهد که به این نشانی ایمیل می‌کنیم. اگر برنامهٔ احراز هویتی به حساب شما متصل بود، دیگر متصل نیست و کدهایش کار نمی‌کنند.{% when "email-code-disabled" %}از این پس ورود به حساب شما در {{ Platform.Name }} دیگر کدی را که به ایمیل شما فرستاده می‌شود نمی‌خواهد.{% when "authenticator-replaced-email-code" %}همین حالا یک برنامهٔ احراز هویت به‌جای کدهای ورود ایمیلی به حساب شما در {{ Platform.Name }} متصل شد. اکنون ورود، کدی از همین برنامه می‌خواهد؛ کدهای ارسال‌شده با ایمیل و کدهای بازیابی قبلی شما دیگر کار نمی‌کنند.{% when "passkey-registered" %}همین حالا یک کلید عبور به حساب {{ Platform.Name }} شما افزوده شد. دستگاهی که آن را دارد اکنون می‌تواند با اثر انگشت، چهره یا PIN و بدون رمز عبور وارد حساب شما شود.{% when "passkey-removed" %}همین حالا یک کلید عبور از حساب {{ Platform.Name }} شما حذف شد. دیگر با آن نمی‌توان وارد شد و نشست‌های دیگر شما بسته شدند.{% when "passkey-removed-password-change" %}کلید عبور شما{% if PasskeyName %} «{{ PasskeyName }}»{% endif %}{% if PasskeyAddedAt %} که در {{ PasskeyAddedAt }} افزوده شده بود،{% endif %} هنگام تغییر رمز عبور حساب {{ Platform.Name }} شما حذف شد. این کلید در 72 ساعت پیش از این تغییر افزوده شده بود و کلیدی به این تازگی ممکن است متعلق به شخص دیگری باشد، بنابراین دیگر با آن نمی‌توان وارد شد.{% when "passkey-removed-password-reset" %}کلید عبور شما{% if PasskeyName %} «{{ PasskeyName }}»{% endif %}{% if PasskeyAddedAt %} که در {{ PasskeyAddedAt }} افزوده شده بود،{% endif %} هنگام تعیین رمز عبور حساب {{ Platform.Name }} شما با پیوند بازنشانی حذف شد. این کلید در 72 ساعت پیش از استفاده از این پیوند افزوده شده بود و کلیدی به این تازگی ممکن است متعلق به شخص دیگری باشد، بنابراین دیگر با آن نمی‌توان وارد شد.{% when "passkey-removed-admin-lock" %}کلید عبور شما{% if PasskeyName %} «{{ PasskeyName }}»{% endif %}{% if PasskeyAddedAt %} که در {{ PasskeyAddedAt }} افزوده شده بود،{% endif %} هنگامی که یک مدیر حساب {{ Platform.Name }} شما را قفل کرد حذف شد. این کلید در 72 ساعت پیش از قفل شدن افزوده شده بود و کلیدی به این تازگی ممکن است متعلق به شخص دیگری باشد، بنابراین دیگر با آن نمی‌توان وارد شد.{% else %}تنظیمات احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} هم‌اکنون تغییر کرد.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">جزئیات تغییر</p>
    <p class="notice-text">زمان: {{ OccurredAtUtc }}{% if DeviceName and DeviceName != "" %}<br />دستگاه: {{ DeviceName }}{% endif %}</p>
</div>
<p class="message">{% case ChangeKind %}{% when "passkey-removed-password-change" %}اگر این کلید عبور از آنِ شما بود، پس از ورود دوباره آن را بیفزایید. اگر نبود، کسی به حساب شما دسترسی داشته است: تنظیمات امنیتی را بررسی کنید.{% when "passkey-removed-password-reset" %}اگر این کلید عبور از آنِ شما بود، پس از ورود دوباره آن را بیفزایید. اگر نبود، کسی به حساب شما دسترسی داشته است: تنظیمات امنیتی را بررسی کنید.{% when "passkey-removed-admin-lock" %}اگر این کلید عبور از آنِ شما بود، پس از آنکه مدیر قفل را برداشت دوباره آن را بیفزایید. اگر نبود، کسی به حساب شما دسترسی داشته است: با مدیر سیستم تماس بگیرید.{% else %}اگر این تغییر را نه خودتان انجام داده‌اید و نه درخواستش را داده‌اید، ممکن است شخص دیگری بتواند به جای شما وارد شود. بی‌درنگ رمز عبور را تغییر دهید و تنظیمات امنیتی را بررسی کنید. اگر دیگر نمی‌توانید وارد شوید، با مدیر سیستم تماس بگیرید.{% endcase %}</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بررسی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0003-000000000021'
    WHERE [Id] = '42000000-0000-0000-0000-000000000021'
      AND [PublishedVersionId] = '43000000-0000-0000-0002-000000000021';

    PRINT 'Created two-factor-changed template version 3 (7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-changed template version 3 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 22: two-factor-bind-code (global, Email channel)
--
-- The code an account enters, together with its authenticator code, before it
-- turns on its FIRST second factor: whoever holds only the password cannot bind
-- an authenticator of their own without it. A reader who did not ask for it
-- learns two things - someone may know the password, so change it, and without
-- this code they cannot finish. No link: a code message is read, never clicked,
-- and a mail scanner's prefetch must find nothing to follow.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000022')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000022', '40000000-0000-0000-0000-000000000022', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000022', '42000000-0000-0000-0000-000000000022', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0022-000000000001', '43000000-0000-0000-0000-000000000022', N'en', N'Your code to turn on two-factor authentication',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Confirm it is you turning on two-factor authentication</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Someone signed in to your {{ Platform.Name }} account and is turning on two-factor authentication for it. If it is you, enter the code below together with the code from your authenticator app. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Request details</p>
    <p class="notice-text">When: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />Device: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />From: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">If this was not you</p>
    <p class="notice-text">Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Someone else may know your password: change it now. Without this code they cannot turn on two-factor authentication on your account.</p>
</div>'),
    ('44000000-0000-0000-0022-000000000002', '43000000-0000-0000-0000-000000000022', N'ar', N'رمز تفعيل المصادقة الثنائية في حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>أكِّد أنك من يفعّل المصادقة الثنائية</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">سجّل أحدهم الدخول إلى حسابك على {{ Platform.Name }}، وهو يفعّل فيه المصادقة الثنائية. فإن كنت أنت، فأدخل الرمز أدناه مع الرمز الذي يعرضه تطبيق المصادقة. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل الطلب</p>
    <p class="notice-text">الوقت: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />الجهاز: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />من العنوان: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">إن لم تكن أنت</p>
    <p class="notice-text">لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. فقد يعرف شخص آخر كلمة مرورك: غيّرها الآن. ولن يستطيع تفعيل المصادقة الثنائية في حسابك بدون هذا الرمز.</p>
</div>'),
    ('44000000-0000-0000-0022-000000000003', '43000000-0000-0000-0000-000000000022', N'tr', N'İki adımlı doğrulamayı açma kodunuz',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>İki adımlı doğrulamayı açanın siz olduğunuzu onaylayın</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Biri {{ Platform.Name }} hesabınıza giriş yaptı ve hesabınızda iki adımlı doğrulamayı açıyor. Bu sizseniz, aşağıdaki kodu doğrulayıcı uygulamanızdaki kodla birlikte girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">İstek ayrıntıları</p>
    <p class="notice-text">Zaman: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />Cihaz: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />Nereden: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Bu siz değilseniz</p>
    <p class="notice-text">Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Başka biri parolanızı biliyor olabilir: parolanızı hemen değiştirin. Bu kod olmadan hesabınızda iki adımlı doğrulamayı açamaz.</p>
</div>'),
    ('44000000-0000-0000-0022-000000000004', '43000000-0000-0000-0000-000000000022', N'fr', N'Votre code pour activer l''authentification à deux facteurs',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Confirmez que c''est bien vous qui activez l''authentification à deux facteurs</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Quelqu''un s''est connecté à votre compte {{ Platform.Name }} et y active l''authentification à deux facteurs. Si c''est vous, saisissez le code ci-dessous avec le code de votre application d''authentification. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Détails de la demande</p>
    <p class="notice-text">Date : {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />Appareil : {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />Origine : {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Si ce n''est pas vous</p>
    <p class="notice-text">Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Quelqu''un d''autre connaît peut-être votre mot de passe : changez-le dès maintenant. Sans ce code, il ne peut pas activer l''authentification à deux facteurs sur votre compte.</p>
</div>'),
    ('44000000-0000-0000-0022-000000000005', '43000000-0000-0000-0000-000000000022', N'zh', N'开启双重认证的验证码',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>确认是您本人在开启双重认证</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">有人登录了您的 {{ Platform.Name }} 账户，正在为其开启双重认证。如果是您本人，请将以下验证码与验证器应用中的代码一起输入。验证码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">请求详情</p>
    <p class="notice-text">时间：{{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />设备：{{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />来源：{{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">如果不是您本人</p>
    <p class="notice-text">请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。可能有他人知道您的密码：请立即修改密码。没有此验证码，对方无法在您的账户上开启双重认证。</p>
</div>'),
    ('44000000-0000-0000-0022-000000000006', '43000000-0000-0000-0000-000000000022', N'ur', N'دو مرحلہ توثیق فعال کرنے کا کوڈ',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>تصدیق کریں کہ دو مرحلہ توثیق آپ ہی فعال کر رہے ہیں</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">کسی نے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کیا ہے اور اس پر دو مرحلہ توثیق فعال کر رہا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اپنی تصدیقی ایپ کے کوڈ کے ساتھ درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">درخواست کی تفصیلات</p>
    <p class="notice-text">وقت: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />آلہ: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />کہاں سے: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر یہ آپ نہیں ہیں</p>
    <p class="notice-text">کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ ہو سکتا ہے کسی اور کو آپ کا پاس ورڈ معلوم ہو: ابھی اپنا پاس ورڈ تبدیل کریں۔ اس کوڈ کے بغیر وہ آپ کے اکاؤنٹ پر دو مرحلہ توثیق فعال نہیں کر سکتا۔</p>
</div>'),
    ('44000000-0000-0000-0022-000000000007', '43000000-0000-0000-0000-000000000022', N'fa', N'کد فعال‌سازی احراز هویت دومرحله‌ای',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>تأیید کنید که خودتان احراز هویت دومرحله‌ای را فعال می‌کنید</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">کسی وارد حساب شما در {{ Platform.Name }} شده و در حال فعال کردن احراز هویت دومرحله‌ای برای آن است. اگر خودتان هستید، کد زیر را همراه با کد برنامهٔ احراز هویت وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">جزئیات درخواست</p>
    <p class="notice-text">زمان: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />دستگاه: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />از نشانی: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر شما نبودید</p>
    <p class="notice-text">کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. ممکن است شخص دیگری رمز عبور شما را بداند: همین حالا آن را تغییر دهید. بدون این کد، او نمی‌تواند احراز هویت دومرحله‌ای را روی حساب شما فعال کند.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000022'
    WHERE [Id] = '42000000-0000-0000-0000-000000000022';

    PRINT 'Created two-factor-bind-code template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-bind-code template already exists';
END
GO

-- ============================================================
-- Template 22, version 2: two-factor-bind-code, worded by the factor being added (S20)
--
-- Since S20 the same code is the first-factor proof of a passkey too (ARR-1049). The
-- sender says which factor the code finishes adding (Factor: authenticator-app or
-- passkey, REVIEW 150 F11). For the authenticator app, and for any other value, every
-- word is version 1's ({% else %}), so nothing changes for anyone who binds the app. For a
-- passkey the subject, the heading, the lead and the "if this was not you" text say
-- plainly what the code does: it lets the device that holds the passkey sign in with its
-- fingerprint, face or PIN, without the password; do not enter it unless it is you.
--
-- Published only while the seeded version 1 is the published one, under the next free
-- version number, as for template 21's later versions.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000022')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0002-000000000022')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0002-000000000022', '42000000-0000-0000-0000-000000000022',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'Worded by the factor being added: an authenticator app or a passkey (S20)', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000022';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0002-0022-000000000001', '43000000-0000-0000-0002-000000000022', N'en', N'{% if Factor == "passkey" %}Your code to add a passkey{% else %}Your code to turn on two-factor authentication{% endif %}',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% if Factor == "passkey" %}Confirm it is you adding a passkey{% else %}Confirm it is you turning on two-factor authentication{% endif %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% if Factor == "passkey" %}Someone signed in to your {{ Platform.Name }} account and is adding a passkey to it. A passkey lets the device that holds it sign in to your account with its fingerprint, face or PIN, without your password. If it is you, enter the code below where you were asked for it. It expires in {{ ExpirationMinutes }} minutes.{% else %}Someone signed in to your {{ Platform.Name }} account and is turning on two-factor authentication for it. If it is you, enter the code below together with the code from your authenticator app. It expires in {{ ExpirationMinutes }} minutes.{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Request details</p>
    <p class="notice-text">When: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />Device: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />From: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">If this was not you</p>
    <p class="notice-text">{% if Factor == "passkey" %}Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Whoever has it can let their own device sign in to your account without your password. Someone else may know your password: change it now. Without this code they cannot add a passkey to your account.{% else %}Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Someone else may know your password: change it now. Without this code they cannot turn on two-factor authentication on your account.{% endif %}</p>
</div>'),
    ('44000000-0000-0002-0022-000000000002', '43000000-0000-0000-0002-000000000022', N'ar', N'{% if Factor == "passkey" %}رمز إضافة مفتاح مرور إلى حسابك{% else %}رمز تفعيل المصادقة الثنائية في حسابك{% endif %}',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% if Factor == "passkey" %}أكِّد أنك من يضيف مفتاح المرور{% else %}أكِّد أنك من يفعّل المصادقة الثنائية{% endif %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% if Factor == "passkey" %}سجّل أحدهم الدخول إلى حسابك على {{ Platform.Name }}، وهو يضيف إليه مفتاح مرور. ومفتاح المرور يتيح للجهاز الذي يحمله الدخول إلى حسابك ببصمة الإصبع أو الوجه أو رمز PIN، دون كلمة المرور. فإن كنت أنت، فأدخل الرمز أدناه حيث طُلب منك. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.{% else %}سجّل أحدهم الدخول إلى حسابك على {{ Platform.Name }}، وهو يفعّل فيه المصادقة الثنائية. فإن كنت أنت، فأدخل الرمز أدناه مع الرمز الذي يعرضه تطبيق المصادقة. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل الطلب</p>
    <p class="notice-text">الوقت: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />الجهاز: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />من العنوان: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">إن لم تكن أنت</p>
    <p class="notice-text">{% if Factor == "passkey" %}لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. فمن يملكه يستطيع أن يجعل جهازه يدخل إلى حسابك دون كلمة المرور. وقد يعرف شخص آخر كلمة مرورك: غيّرها الآن. ولن يستطيع إضافة مفتاح مرور إلى حسابك بدون هذا الرمز.{% else %}لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. فقد يعرف شخص آخر كلمة مرورك: غيّرها الآن. ولن يستطيع تفعيل المصادقة الثنائية في حسابك بدون هذا الرمز.{% endif %}</p>
</div>'),
    ('44000000-0000-0002-0022-000000000003', '43000000-0000-0000-0002-000000000022', N'tr', N'{% if Factor == "passkey" %}Geçiş anahtarı ekleme kodunuz{% else %}İki adımlı doğrulamayı açma kodunuz{% endif %}',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% if Factor == "passkey" %}Geçiş anahtarını ekleyenin siz olduğunuzu onaylayın{% else %}İki adımlı doğrulamayı açanın siz olduğunuzu onaylayın{% endif %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% if Factor == "passkey" %}Biri {{ Platform.Name }} hesabınıza giriş yaptı ve hesabınıza bir geçiş anahtarı ekliyor. Geçiş anahtarı, onu taşıyan cihazın parmak izi, yüz veya PIN ile, parolanız olmadan hesabınıza giriş yapmasını sağlar. Bu sizseniz, aşağıdaki kodu istendiği yere girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.{% else %}Biri {{ Platform.Name }} hesabınıza giriş yaptı ve hesabınızda iki adımlı doğrulamayı açıyor. Bu sizseniz, aşağıdaki kodu doğrulayıcı uygulamanızdaki kodla birlikte girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolacaktır.{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">İstek ayrıntıları</p>
    <p class="notice-text">Zaman: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />Cihaz: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />Nereden: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Bu siz değilseniz</p>
    <p class="notice-text">{% if Factor == "passkey" %}Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Kodu ele geçiren kişi, kendi cihazının parolanız olmadan hesabınıza giriş yapmasını sağlayabilir. Başka biri parolanızı biliyor olabilir: parolanızı hemen değiştirin. Bu kod olmadan hesabınıza geçiş anahtarı ekleyemez.{% else %}Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Başka biri parolanızı biliyor olabilir: parolanızı hemen değiştirin. Bu kod olmadan hesabınızda iki adımlı doğrulamayı açamaz.{% endif %}</p>
</div>'),
    ('44000000-0000-0002-0022-000000000004', '43000000-0000-0000-0002-000000000022', N'fr', N'{% if Factor == "passkey" %}Votre code pour ajouter une clé d''accès{% else %}Votre code pour activer l''authentification à deux facteurs{% endif %}',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% if Factor == "passkey" %}Confirmez que c''est bien vous qui ajoutez une clé d''accès{% else %}Confirmez que c''est bien vous qui activez l''authentification à deux facteurs{% endif %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% if Factor == "passkey" %}Quelqu''un s''est connecté à votre compte {{ Platform.Name }} et y ajoute une clé d''accès. Une clé d''accès permet à l''appareil qui la détient de se connecter à votre compte avec son empreinte, son visage ou son code PIN, sans votre mot de passe. Si c''est vous, saisissez le code ci-dessous là où il vous est demandé. Il expirera dans {{ ExpirationMinutes }} minutes.{% else %}Quelqu''un s''est connecté à votre compte {{ Platform.Name }} et y active l''authentification à deux facteurs. Si c''est vous, saisissez le code ci-dessous avec le code de votre application d''authentification. Il expirera dans {{ ExpirationMinutes }} minutes.{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Détails de la demande</p>
    <p class="notice-text">Date : {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />Appareil : {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />Origine : {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Si ce n''est pas vous</p>
    <p class="notice-text">{% if Factor == "passkey" %}Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Quiconque le détient peut permettre à son propre appareil de se connecter à votre compte sans votre mot de passe. Quelqu''un d''autre connaît peut-être votre mot de passe : changez-le dès maintenant. Sans ce code, il ne peut pas ajouter de clé d''accès à votre compte.{% else %}Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Quelqu''un d''autre connaît peut-être votre mot de passe : changez-le dès maintenant. Sans ce code, il ne peut pas activer l''authentification à deux facteurs sur votre compte.{% endif %}</p>
</div>'),
    ('44000000-0000-0002-0022-000000000005', '43000000-0000-0000-0002-000000000022', N'zh', N'{% if Factor == "passkey" %}添加通行密钥的验证码{% else %}开启双重认证的验证码{% endif %}',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% if Factor == "passkey" %}确认是您本人在添加通行密钥{% else %}确认是您本人在开启双重认证{% endif %}</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% if Factor == "passkey" %}有人登录了您的 {{ Platform.Name }} 账户，正在为其添加通行密钥。通行密钥可让持有它的设备通过指纹、面容或 PIN 登录您的账户，无需密码。如果是您本人，请在提示处输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效。{% else %}有人登录了您的 {{ Platform.Name }} 账户，正在为其开启双重认证。如果是您本人，请将以下验证码与验证器应用中的代码一起输入。验证码将在 {{ ExpirationMinutes }} 分钟后失效。{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">请求详情</p>
    <p class="notice-text">时间：{{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />设备：{{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />来源：{{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">如果不是您本人</p>
    <p class="notice-text">{% if Factor == "passkey" %}请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。拿到它的人可以让自己的设备不用密码就登录您的账户。可能有他人知道您的密码：请立即修改密码。没有此验证码，对方无法为您的账户添加通行密钥。{% else %}请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。可能有他人知道您的密码：请立即修改密码。没有此验证码，对方无法在您的账户上开启双重认证。{% endif %}</p>
</div>'),
    ('44000000-0000-0002-0022-000000000006', '43000000-0000-0000-0002-000000000022', N'ur', N'{% if Factor == "passkey" %}پاس کی شامل کرنے کا کوڈ{% else %}دو مرحلہ توثیق فعال کرنے کا کوڈ{% endif %}',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% if Factor == "passkey" %}تصدیق کریں کہ پاس کی آپ ہی شامل کر رہے ہیں{% else %}تصدیق کریں کہ دو مرحلہ توثیق آپ ہی فعال کر رہے ہیں{% endif %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% if Factor == "passkey" %}کسی نے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کیا ہے اور اس میں ایک پاس کی شامل کر رہا ہے۔ پاس کی اُس آلے کو، جس میں وہ موجود ہو، فنگر پرنٹ، چہرے یا PIN سے، پاس ورڈ کے بغیر، آپ کے اکاؤنٹ میں سائن اِن کرنے دیتی ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ وہاں درج کریں جہاں پوچھا گیا ہے۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔{% else %}کسی نے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کیا ہے اور اس پر دو مرحلہ توثیق فعال کر رہا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اپنی تصدیقی ایپ کے کوڈ کے ساتھ درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">درخواست کی تفصیلات</p>
    <p class="notice-text">وقت: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />آلہ: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />کہاں سے: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر یہ آپ نہیں ہیں</p>
    <p class="notice-text">{% if Factor == "passkey" %}کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ جس کے پاس یہ کوڈ ہو وہ اپنے آلے کو پاس ورڈ کے بغیر آپ کے اکاؤنٹ میں سائن اِن کرنے دے سکتا ہے۔ ہو سکتا ہے کسی اور کو آپ کا پاس ورڈ معلوم ہو: ابھی اپنا پاس ورڈ تبدیل کریں۔ اس کوڈ کے بغیر وہ آپ کے اکاؤنٹ میں پاس کی شامل نہیں کر سکتا۔{% else %}کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ ہو سکتا ہے کسی اور کو آپ کا پاس ورڈ معلوم ہو: ابھی اپنا پاس ورڈ تبدیل کریں۔ اس کوڈ کے بغیر وہ آپ کے اکاؤنٹ پر دو مرحلہ توثیق فعال نہیں کر سکتا۔{% endif %}</p>
</div>'),
    ('44000000-0000-0002-0022-000000000007', '43000000-0000-0000-0002-000000000022', N'fa', N'{% if Factor == "passkey" %}کد افزودن کلید عبور{% else %}کد فعال‌سازی احراز هویت دومرحله‌ای{% endif %}',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% if Factor == "passkey" %}تأیید کنید که خودتان کلید عبور را می‌افزایید{% else %}تأیید کنید که خودتان احراز هویت دومرحله‌ای را فعال می‌کنید{% endif %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% if Factor == "passkey" %}کسی وارد حساب شما در {{ Platform.Name }} شده و در حال افزودن یک کلید عبور به آن است. کلید عبور به دستگاهی که آن را دارد اجازه می‌دهد با اثر انگشت، چهره یا PIN و بدون رمز عبور وارد حساب شما شود. اگر خودتان هستید، کد زیر را در جایی که از شما خواسته شده وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.{% else %}کسی وارد حساب شما در {{ Platform.Name }} شده و در حال فعال کردن احراز هویت دومرحله‌ای برای آن است. اگر خودتان هستید، کد زیر را همراه با کد برنامهٔ احراز هویت وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.{% endif %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">جزئیات درخواست</p>
    <p class="notice-text">زمان: {{ RequestedAt }}{% if DeviceName and DeviceName != "" %}<br />دستگاه: {{ DeviceName }}{% endif %}{% if IpAddress and IpAddress != "" %}<br />از نشانی: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر شما نبودید</p>
    <p class="notice-text">{% if Factor == "passkey" %}کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. هر کس آن را داشته باشد می‌تواند دستگاه خودش را بدون رمز عبور وارد حساب شما کند. ممکن است شخص دیگری رمز عبور شما را بداند: همین حالا آن را تغییر دهید. بدون این کد، او نمی‌تواند کلید عبوری به حساب شما بیفزاید.{% else %}کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. ممکن است شخص دیگری رمز عبور شما را بداند: همین حالا آن را تغییر دهید. بدون این کد، او نمی‌تواند احراز هویت دومرحله‌ای را روی حساب شما فعال کند.{% endif %}</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0002-000000000022'
    WHERE [Id] = '42000000-0000-0000-0000-000000000022'
      AND [PublishedVersionId] = '43000000-0000-0000-0000-000000000022';

    PRINT 'Created two-factor-bind-code template version 2 (7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-bind-code template version 2 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 23: two-factor-hard-locked (global, Email channel)
--
-- Sent when an account's second factor reaches the consecutive-failure limit
-- (Password:ConsecutiveFailureLimit) and accepts no code until it is reset:
-- once to the account's owner and once to each administrator who could reset
-- it now. ONE template, told apart by Audience. The owner learns that whoever
-- entered the codes passed the first sign-in step (the password, or a sign-in
-- provider linked to the account), and the two steps out: reset the password
-- by email (the button), then ask an administrator. An administrator
-- learns the three steps before the reset: confirm the person outside email,
-- the owner's password reset first (until then the reset is refused), then the
-- console's reset. Any other Audience value reads the owner's wording, which
-- names nothing about the administrators. No address, no device, no code.
-- Links go to ordinary pages (the forgotten-password page, the account in the
-- console), never to a one-click action a mail scanner's prefetch could fire.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000023')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000023', '40000000-0000-0000-0000-000000000023', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000023', '42000000-0000-0000-0000-000000000023', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0023-000000000001', '43000000-0000-0000-0000-000000000023', N'en', N'Two-factor authentication locked after too many wrong codes',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% if Audience == "administrator" %}An account''s two-factor authentication is locked{% else %}Your two-factor authentication is locked{% endif %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
{% if Audience == "administrator" %}<p class="message">After {{ FailedAttempts }} wrong codes in a row, two-factor authentication on the {{ Platform.Name }} account <span dir="auto">{{ AccountName }}</span> no longer accepts any code, from the authenticator app or a recovery code. Whoever entered them had already passed the first sign-in step, with the account''s password or a sign-in provider linked to it (such as Google). You are told because you can reset two-factor authentication for this account, and its owner may ask you to.</p>
<div class="notice">
    <p class="notice-title">Before you reset it</p>
    <p class="notice-text">1. Confirm that the request really comes from the account''s owner, outside email: by phone, in person, or through a channel you already trust.<br />2. Ask the owner to reset the password by email first, from "Forgot password?" on the sign-in page. Until then, your reset is refused.<br />3. Then open the account from the link below and choose "Reset two-factor".</p>
</div>
<div class="notice">
    <p class="notice-title">Lock details</p>
    <p class="notice-text">Account: <span dir="auto">{{ AccountName }}</span> ({{ AccountId }})<br />Locked: {{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">Open the account</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">After {{ FailedAttempts }} wrong codes in a row, two-factor authentication on your {{ Platform.Name }} account no longer accepts any code, from your authenticator app or a recovery code. Whoever entered them had already passed the first sign-in step, with your password or a sign-in provider linked to your account (such as Google), so someone else may know your password or control that provider account.</p>
<div class="notice">
    <p class="notice-title">What to do now</p>
    <p class="notice-text">1. Reset your password now, from "Forgot password?" on the sign-in page. The old password then stops working, but this does not unlock two-factor authentication by itself. If you sign in with a linked provider, secure that account too.<br />2. Then ask an administrator to reset your two-factor authentication. They will confirm that it is you first, and you set it up again at your next sign-in.</p>
</div>
<div class="notice">
    <p class="notice-title">Lock details</p>
    <p class="notice-text">Locked: {{ OccurredAtUtc }}</p>
</div>
<p class="message">If you entered these codes yourself, follow the same two steps.</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">Reset your password</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0023-000000000002', '43000000-0000-0000-0000-000000000023', N'ar', N'قُفلت المصادقة الثنائية بعد رموز خاطئة كثيرة',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% if Audience == "administrator" %}قُفلت المصادقة الثنائية في أحد الحسابات{% else %}قُفلت المصادقة الثنائية في حسابك{% endif %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
{% if Audience == "administrator" %}<p class="message">بعد {{ FailedAttempts }} من الرموز الخاطئة المتتالية، لم تعد المصادقة الثنائية في حساب <span dir="auto">{{ AccountName }}</span> على {{ Platform.Name }} تقبل أي رمز، لا من تطبيق المصادقة ولا من رموز الاسترداد. ومن أدخل هذه الرموز كان قد اجتاز خطوة الدخول الأولى، بكلمة مرور الحساب أو بمزوّد دخول مرتبط به (مثل Google). وتصلك هذه الرسالة لأنك تستطيع إعادة ضبط المصادقة الثنائية لهذا الحساب، وقد يطلب صاحبه ذلك منك.</p>
<div class="notice">
    <p class="notice-title">قبل أن تعيد ضبطها</p>
    <p class="notice-text">1. تحقّق من أن الطلب صادر فعلًا عن صاحب الحساب، بوسيلة غير البريد: بالهاتف، أو حضوريًّا، أو بقناة تثق بها من قبل.<br />2. اطلب من صاحب الحساب أن يعيد تعيين كلمة المرور عبر البريد أولًا، من «هل نسيت كلمة المرور؟» في صفحة تسجيل الدخول. وإلى أن يفعل ذلك تُرفض إعادة الضبط منك.<br />3. ثم افتح الحساب من الرابط أدناه، واختر «إعادة ضبط المصادقة الثنائية».</p>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل القفل</p>
    <p class="notice-text">الحساب: <span dir="auto">{{ AccountName }}</span> ({{ AccountId }})<br />وقت القفل: {{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">فتح الحساب</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">بعد {{ FailedAttempts }} من الرموز الخاطئة المتتالية، لم تعد المصادقة الثنائية في حسابك على {{ Platform.Name }} تقبل أي رمز، لا من تطبيق المصادقة ولا من رموز الاسترداد. ومن أدخل هذه الرموز كان قد اجتاز خطوة الدخول الأولى، بكلمة مرورك أو بمزوّد دخول مرتبط بحسابك (مثل Google)، فقد يعرف غيرك كلمة مرورك أو يتحكّم في حسابك لدى ذلك المزوّد.</p>
<div class="notice">
    <p class="notice-title">ما الذي تفعله الآن</p>
    <p class="notice-text">1. أعد تعيين كلمة المرور الآن من «هل نسيت كلمة المرور؟» في صفحة تسجيل الدخول. فتتوقف كلمة المرور القديمة عن العمل، لكن ذلك وحده لا يفتح المصادقة الثنائية. وإن كنت تدخل بمزوّد مرتبط، فأمّن حسابك لديه أيضًا.<br />2. ثم اطلب من مسؤول أن يعيد ضبط المصادقة الثنائية لحسابك. وسيتحقق المسؤول من هويتك أولًا، ثم تُعدّها من جديد عند دخولك التالي.</p>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل القفل</p>
    <p class="notice-text">وقت القفل: {{ OccurredAtUtc }}</p>
</div>
<p class="message">وإن كنت أنت من أدخل هذه الرموز، فاتبع الخطوتين نفسيهما.</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">إعادة تعيين كلمة المرور</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0023-000000000003', '43000000-0000-0000-0000-000000000023', N'tr', N'Çok sayıda hatalı koddan sonra iki adımlı doğrulama kilitlendi',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% if Audience == "administrator" %}Bir hesabın iki adımlı doğrulaması kilitlendi{% else %}İki adımlı doğrulamanız kilitlendi{% endif %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
{% if Audience == "administrator" %}<p class="message">Art arda {{ FailedAttempts }} hatalı koddan sonra {{ Platform.Name }} hesabı <span dir="auto">{{ AccountName }}</span> için iki adımlı doğrulama artık hiçbir kodu kabul etmiyor: ne doğrulama uygulamasından ne de bir kurtarma kodundan. Bu kodları giren kişi, oturum açmanın ilk adımını hesabın parolasıyla ya da hesaba bağlı bir oturum açma sağlayıcısıyla (Google gibi) zaten geçmişti. Bu hesabın iki adımlı doğrulamasını sıfırlayabildiğiniz için bu mesajı alıyorsunuz; hesap sahibi bunu sizden isteyebilir.</p>
<div class="notice">
    <p class="notice-title">Sıfırlamadan önce</p>
    <p class="notice-text">1. Talebin gerçekten hesap sahibinden geldiğini e-posta dışında bir yolla doğrulayın: telefonla, yüz yüze ya da zaten güvendiğiniz bir kanaldan.<br />2. Hesap sahibinden önce giriş sayfasındaki «Parolanızı mı unuttunuz?» bağlantısıyla parolasını e-postayla sıfırlamasını isteyin. Bunu yapana kadar sıfırlamanız reddedilir.<br />3. Ardından aşağıdaki bağlantıdan hesabı açın ve «İki adımlı doğrulamayı sıfırla» seçeneğini seçin.</p>
</div>
<div class="notice">
    <p class="notice-title">Kilit ayrıntıları</p>
    <p class="notice-text">Hesap: <span dir="auto">{{ AccountName }}</span> ({{ AccountId }})<br />Kilitlenme: {{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">Hesabı aç</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">Art arda {{ FailedAttempts }} hatalı koddan sonra {{ Platform.Name }} hesabınızdaki iki adımlı doğrulama artık hiçbir kodu kabul etmiyor: ne doğrulama uygulamanızdan ne de bir kurtarma kodundan. Bu kodları giren kişi, oturum açmanın ilk adımını parolanızla ya da hesabınıza bağlı bir oturum açma sağlayıcısıyla (Google gibi) zaten geçmişti; yani parolanızı başka biri biliyor ya da o sağlayıcıdaki hesabınızı başka biri kontrol ediyor olabilir.</p>
<div class="notice">
    <p class="notice-title">Şimdi ne yapmalısınız</p>
    <p class="notice-text">1. Giriş sayfasındaki «Parolanızı mı unuttunuz?» bağlantısıyla parolanızı hemen sıfırlayın. Eski parola artık çalışmaz, ancak bu tek başına iki adımlı doğrulamanın kilidini açmaz. Bağlı bir sağlayıcıyla oturum açıyorsanız o hesabı da güvene alın.<br />2. Ardından bir yöneticiden iki adımlı doğrulamanızı sıfırlamasını isteyin. Yönetici önce sizin olduğunuzu doğrular; bir sonraki oturum açışınızda iki adımlı doğrulamayı yeniden kurarsınız.</p>
</div>
<div class="notice">
    <p class="notice-title">Kilit ayrıntıları</p>
    <p class="notice-text">Kilitlenme: {{ OccurredAtUtc }}</p>
</div>
<p class="message">Bu kodları kendiniz girdiyseniz de aynı iki adımı izleyin.</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">Parolanızı sıfırlayın</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0023-000000000004', '43000000-0000-0000-0000-000000000023', N'fr', N'Authentification à deux facteurs verrouillée après trop de codes erronés',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% if Audience == "administrator" %}L''authentification à deux facteurs d''un compte est verrouillée{% else %}Votre authentification à deux facteurs est verrouillée{% endif %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
{% if Audience == "administrator" %}<p class="message">Après {{ FailedAttempts }} codes erronés d''affilée, l''authentification à deux facteurs du compte {{ Platform.Name }} <span dir="auto">{{ AccountName }}</span> n''accepte plus aucun code, ni de l''application d''authentification ni de code de récupération. La personne qui les a saisis avait déjà franchi la première étape de connexion, avec le mot de passe du compte ou un fournisseur de connexion qui lui est lié (comme Google). Vous recevez ce message parce que vous pouvez réinitialiser l''authentification à deux facteurs de ce compte, et son titulaire pourrait vous le demander.</p>
<div class="notice">
    <p class="notice-title">Avant de la réinitialiser</p>
    <p class="notice-text">1. Vérifiez que la demande vient bien du titulaire du compte, par un autre moyen que l''e-mail : par téléphone, en personne ou par un canal auquel vous faites déjà confiance.<br />2. Demandez au titulaire de réinitialiser d''abord son mot de passe par e-mail, depuis « Mot de passe oublié ? » sur la page de connexion. Tant qu''il ne l''a pas fait, votre réinitialisation est refusée.<br />3. Ouvrez ensuite le compte avec le lien ci-dessous et choisissez « Réinitialiser la double authentification ».</p>
</div>
<div class="notice">
    <p class="notice-title">Détails du verrouillage</p>
    <p class="notice-text">Compte : <span dir="auto">{{ AccountName }}</span> ({{ AccountId }})<br />Verrouillée le : {{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">Ouvrir le compte</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">Après {{ FailedAttempts }} codes erronés d''affilée, l''authentification à deux facteurs de votre compte {{ Platform.Name }} n''accepte plus aucun code, ni de votre application d''authentification ni de code de récupération. La personne qui les a saisis avait déjà franchi la première étape de connexion, avec votre mot de passe ou un fournisseur de connexion lié à votre compte (comme Google) : quelqu''un d''autre connaît peut-être votre mot de passe ou contrôle votre compte chez ce fournisseur.</p>
<div class="notice">
    <p class="notice-title">Que faire maintenant</p>
    <p class="notice-text">1. Réinitialisez dès maintenant votre mot de passe, depuis « Mot de passe oublié ? » sur la page de connexion. L''ancien mot de passe cesse alors de fonctionner, mais cela ne déverrouille pas à lui seul l''authentification à deux facteurs. Si vous vous connectez avec un fournisseur lié, sécurisez aussi ce compte.<br />2. Demandez ensuite à un administrateur de réinitialiser votre authentification à deux facteurs. Il vérifiera d''abord qu''il s''agit bien de vous, puis vous la configurerez de nouveau à votre prochaine connexion.</p>
</div>
<div class="notice">
    <p class="notice-title">Détails du verrouillage</p>
    <p class="notice-text">Verrouillée le : {{ OccurredAtUtc }}</p>
</div>
<p class="message">Si c''est vous qui avez saisi ces codes, suivez les deux mêmes étapes.</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">Réinitialiser votre mot de passe</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0023-000000000005', '43000000-0000-0000-0000-000000000023', N'zh', N'错误代码过多，双重认证已被锁定',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% if Audience == "administrator" %}某个账户的双重认证已被锁定{% else %}您的双重认证已被锁定{% endif %}</h1>
</div>
<p class="message">{{ UserName }}，您好：</p>
{% if Audience == "administrator" %}<p class="message">在连续输入 {{ FailedAttempts }} 个错误代码后，{{ Platform.Name }} 账户 <span dir="auto">{{ AccountName }}</span> 的双重认证已不再接受任何代码，无论来自身份验证器应用还是恢复代码。输入这些代码的人此前已通过登录的第一步，使用的是该账户的密码或与其关联的登录提供方（如 Google）。您收到此邮件，是因为您可以为该账户重置双重认证，账户所有者可能会请您这样做。</p>
<div class="notice">
    <p class="notice-title">重置之前</p>
    <p class="notice-text">1. 通过电子邮件以外的方式确认请求确实来自账户所有者：电话、当面，或您已信任的渠道。<br />2. 请账户所有者先在登录页面通过“忘记密码？”用电子邮件重置密码。在此之前，您的重置会被拒绝。<br />3. 然后通过下方链接打开该账户，选择“重置双重认证”。</p>
</div>
<div class="notice">
    <p class="notice-title">锁定详情</p>
    <p class="notice-text">账户：<span dir="auto">{{ AccountName }}</span>（{{ AccountId }}）<br />锁定时间：{{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">打开账户</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">在连续输入 {{ FailedAttempts }} 个错误代码后，您的 {{ Platform.Name }} 账户的双重认证已不再接受任何代码，无论来自您的身份验证器应用还是恢复代码。输入这些代码的人此前已通过登录的第一步，使用的是您的密码或与您账户关联的登录提供方（如 Google），因此可能有他人知道您的密码，或控制着您在该提供方的账户。</p>
<div class="notice">
    <p class="notice-title">现在该怎么做</p>
    <p class="notice-text">1. 立即在登录页面通过“忘记密码？”重置密码。旧密码随即失效，但仅此一步不会解锁双重认证。如果您通过关联的提供方登录，也请保护好该账户。<br />2. 然后请管理员为您重置双重认证。管理员会先确认是您本人，之后您在下次登录时重新设置双重认证。</p>
</div>
<div class="notice">
    <p class="notice-title">锁定详情</p>
    <p class="notice-text">锁定时间：{{ OccurredAtUtc }}</p>
</div>
<p class="message">如果这些代码是您自己输入的，也请按照同样的两个步骤操作。</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">重置密码</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器：</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0023-000000000006', '43000000-0000-0000-0000-000000000023', N'ur', N'بہت زیادہ غلط کوڈز کے بعد دو مرحلہ توثیق مقفل ہو گئی',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% if Audience == "administrator" %}ایک اکاؤنٹ کی دو مرحلہ توثیق مقفل ہو گئی ہے{% else %}آپ کی دو مرحلہ توثیق مقفل ہو گئی ہے{% endif %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
{% if Audience == "administrator" %}<p class="message">مسلسل {{ FailedAttempts }} غلط کوڈز کے بعد {{ Platform.Name }} کے اکاؤنٹ <span dir="auto">{{ AccountName }}</span> کی دو مرحلہ توثیق اب کوئی کوڈ قبول نہیں کرتی، نہ تصدیقی ایپ کا اور نہ کوئی بازیابی کوڈ۔ یہ کوڈز درج کرنے والا شخص سائن اِن کا پہلا مرحلہ پہلے ہی پار کر چکا تھا، اکاؤنٹ کے پاس ورڈ سے یا اس سے منسلک کسی سائن اِن فراہم کنندہ (جیسے Google) سے۔ آپ کو یہ پیغام اس لیے ملا ہے کہ آپ اس اکاؤنٹ کی دو مرحلہ توثیق ری سیٹ کر سکتے ہیں، اور اس کا مالک آپ سے اس کی درخواست کر سکتا ہے۔</p>
<div class="notice">
    <p class="notice-title">ری سیٹ کرنے سے پہلے</p>
    <p class="notice-text">1. ای میل کے علاوہ کسی ذریعے سے تصدیق کریں کہ درخواست واقعی اکاؤنٹ کے مالک کی ہے: فون پر، بالمشافہ، یا کسی ایسے ذریعے سے جس پر آپ پہلے سے بھروسا کرتے ہیں۔<br />2. اکاؤنٹ کے مالک سے کہیں کہ پہلے سائن اِن صفحے پر «پاس ورڈ بھول گئے؟» سے ای میل کے ذریعے پاس ورڈ ری سیٹ کرے۔ جب تک وہ ایسا نہ کرے، آپ کا ری سیٹ مسترد ہوگا۔<br />3. پھر نیچے دیے گئے لنک سے اکاؤنٹ کھولیں اور «دو مرحلہ توثیق ری سیٹ کریں» منتخب کریں۔</p>
</div>
<div class="notice">
    <p class="notice-title">قفل کی تفصیلات</p>
    <p class="notice-text">اکاؤنٹ: <span dir="auto">{{ AccountName }}</span> ({{ AccountId }})<br />مقفل ہونے کا وقت: {{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">اکاؤنٹ کھولیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">مسلسل {{ FailedAttempts }} غلط کوڈز کے بعد آپ کے {{ Platform.Name }} اکاؤنٹ کی دو مرحلہ توثیق اب کوئی کوڈ قبول نہیں کرتی، نہ آپ کی تصدیقی ایپ کا اور نہ کوئی بازیابی کوڈ۔ یہ کوڈز درج کرنے والا شخص سائن اِن کا پہلا مرحلہ پہلے ہی پار کر چکا تھا، آپ کے پاس ورڈ سے یا آپ کے اکاؤنٹ سے منسلک کسی سائن اِن فراہم کنندہ (جیسے Google) سے، اس لیے ممکن ہے کوئی اور آپ کا پاس ورڈ جانتا ہو یا اس فراہم کنندہ پر آپ کے اکاؤنٹ کو قابو میں رکھتا ہو۔</p>
<div class="notice">
    <p class="notice-title">اب کیا کریں</p>
    <p class="notice-text">1. ابھی سائن اِن صفحے پر «پاس ورڈ بھول گئے؟» سے اپنا پاس ورڈ ری سیٹ کریں۔ پرانا پاس ورڈ کام کرنا چھوڑ دے گا، لیکن صرف اس سے دو مرحلہ توثیق نہیں کھلے گی۔ اگر آپ کسی منسلک فراہم کنندہ سے سائن اِن کرتے ہیں تو اس اکاؤنٹ کو بھی محفوظ کریں۔<br />2. پھر کسی منتظم سے کہیں کہ آپ کی دو مرحلہ توثیق ری سیٹ کرے۔ منتظم پہلے تصدیق کرے گا کہ یہ آپ ہی ہیں، پھر آپ اگلی بار سائن اِن پر اسے دوبارہ ترتیب دیں گے۔</p>
</div>
<div class="notice">
    <p class="notice-title">قفل کی تفصیلات</p>
    <p class="notice-text">مقفل ہونے کا وقت: {{ OccurredAtUtc }}</p>
</div>
<p class="message">اگر یہ کوڈز آپ نے خود درج کیے تھے تو بھی یہی دو مراحل اپنائیں۔</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">اپنا پاس ورڈ ری سیٹ کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0023-000000000007', '43000000-0000-0000-0000-000000000023', N'fa', N'احراز هویت دومرحله‌ای پس از کدهای نادرست بسیار قفل شد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% if Audience == "administrator" %}احراز هویت دومرحله‌ای یک حساب قفل شده است{% else %}احراز هویت دومرحله‌ای شما قفل شده است{% endif %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
{% if Audience == "administrator" %}<p class="message">پس از {{ FailedAttempts }} کد نادرست پیاپی، احراز هویت دومرحله‌ای حساب <span dir="auto">{{ AccountName }}</span> در {{ Platform.Name }} دیگر هیچ کدی را نمی‌پذیرد، نه از برنامهٔ احراز هویت و نه کد بازیابی. کسی که این کدها را وارد کرد پیش‌تر مرحلهٔ نخست ورود را گذرانده بود، با رمز عبور حساب یا با یک ارائه‌دهندهٔ ورودِ پیوندخورده به آن (مانند Google). این پیام را دریافت می‌کنید چون می‌توانید احراز هویت دومرحله‌ای این حساب را بازنشانی کنید و ممکن است صاحب حساب این را از شما بخواهد.</p>
<div class="notice">
    <p class="notice-title">پیش از بازنشانی</p>
    <p class="notice-text">1. از راهی جز ایمیل مطمئن شوید که درخواست واقعاً از صاحب حساب است: تلفنی، حضوری یا از راهی که از پیش به آن اعتماد دارید.<br />2. از صاحب حساب بخواهید ابتدا از «رمز عبور را فراموش کرده‌اید؟» در صفحهٔ ورود، رمز عبور را از طریق ایمیل بازنشانی کند. تا این کار انجام نشود، بازنشانی شما رد می‌شود.<br />3. سپس حساب را از پیوند زیر باز کنید و «بازنشانی احراز دومرحله‌ای» را انتخاب کنید.</p>
</div>
<div class="notice">
    <p class="notice-title">جزئیات قفل</p>
    <p class="notice-text">حساب: <span dir="auto">{{ AccountName }}</span> ({{ AccountId }})<br />زمان قفل: {{ OccurredAtUtc }}</p>
</div>
<div class="button-container">
    <a class="button" href="{{ AccountLink }}">باز کردن حساب</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% else %}<p class="message">پس از {{ FailedAttempts }} کد نادرست پیاپی، احراز هویت دومرحله‌ای حساب شما در {{ Platform.Name }} دیگر هیچ کدی را نمی‌پذیرد، نه از برنامهٔ احراز هویت شما و نه کد بازیابی. کسی که این کدها را وارد کرد پیش‌تر مرحلهٔ نخست ورود را گذرانده بود، با رمز عبور شما یا با یک ارائه‌دهندهٔ ورودِ پیوندخورده به حساب شما (مانند Google)، پس ممکن است شخص دیگری رمز عبور شما را بداند یا حساب شما نزد آن ارائه‌دهنده را در اختیار داشته باشد.</p>
<div class="notice">
    <p class="notice-title">اکنون چه کنید</p>
    <p class="notice-text">1. همین حالا از «رمز عبور را فراموش کرده‌اید؟» در صفحهٔ ورود، رمز عبور خود را بازنشانی کنید. رمز عبور قدیمی دیگر کار نمی‌کند، اما این کار به‌تنهایی قفل احراز هویت دومرحله‌ای را باز نمی‌کند. اگر با یک ارائه‌دهندهٔ پیوندخورده وارد می‌شوید، آن حساب را هم ایمن کنید.<br />2. سپس از یک مدیر بخواهید احراز هویت دومرحله‌ای شما را بازنشانی کند. مدیر پیش از آن مطمئن می‌شود که خود شما هستید و سپس در ورود بعدی آن را دوباره راه‌اندازی می‌کنید.</p>
</div>
<div class="notice">
    <p class="notice-title">جزئیات قفل</p>
    <p class="notice-text">زمان قفل: {{ OccurredAtUtc }}</p>
</div>
<p class="message">اگر این کدها را خودتان وارد کرده‌اید، همین دو گام را دنبال کنید.</p>
<div class="button-container">
    <a class="button" href="{{ ResetPasswordLink }}">بازنشانی رمز عبور</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ResetPasswordLink }}">{{ ResetPasswordLink }}</a></div>{% endif %}');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000023'
    WHERE [Id] = '42000000-0000-0000-0000-000000000023';

    PRINT 'Created two-factor-hard-locked template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-hard-locked template already exists';
END
GO

-- ============================================================
-- Template 24: two-factor-email-code (global, Email channel)
--
-- The code an account whose second factor is email enters after its password,
-- sent only when the person asks for it on the sign-in page. A reader who did
-- not ask for it learns that someone holds the password, so change it, and that
-- without this code they cannot sign in. A newer code replaces this one, which
-- the message says, because a late email is the likeliest way to hold a stale
-- code. No link: a code message is read, never clicked, and the subject carries
-- no code. IpAddress is optional, so its line is printed only with a value.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000024')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000024', '40000000-0000-0000-0000-000000000024', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000024', '42000000-0000-0000-0000-000000000024', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0024-000000000001', '43000000-0000-0000-0000-000000000024', N'en', N'Your sign-in code',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Your code to finish signing in</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Someone entered your password to sign in to your {{ Platform.Name }} account and asked for a code to finish. If it is you, enter the code below on the sign-in page. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Request details</p>
    <p class="notice-text">When: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />From: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">If this was not you</p>
    <p class="notice-text">Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Someone else knows your password: change it now. Without this code they cannot sign in.</p>
</div>'),
    ('44000000-0000-0000-0024-000000000002', '43000000-0000-0000-0000-000000000024', N'ar', N'رمز إكمال تسجيل الدخول إلى حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>رمزك لإكمال تسجيل الدخول</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">أدخل أحدهم كلمة مرور حسابك على {{ Platform.Name }} لتسجيل الدخول، وطلب رمزًا لإكماله. فإن كنت أنت، فأدخل الرمز أدناه في صفحة تسجيل الدخول. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل الطلب</p>
    <p class="notice-text">الوقت: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />من العنوان: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">إن لم تكن أنت</p>
    <p class="notice-text">لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. فشخص آخر يعرف كلمة مرورك: غيّرها الآن. ولن يستطيع تسجيل الدخول بدون هذا الرمز.</p>
</div>'),
    ('44000000-0000-0000-0024-000000000003', '43000000-0000-0000-0000-000000000024', N'tr', N'Giriş kodunuz',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Girişi tamamlama kodunuz</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Biri {{ Platform.Name }} hesabınıza giriş yapmak için parolanızı girdi ve girişi tamamlamak için bir kod istedi. Bu sizseniz, aşağıdaki kodu giriş sayfasına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">İstek ayrıntıları</p>
    <p class="notice-text">Zaman: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />Nereden: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Bu siz değilseniz</p>
    <p class="notice-text">Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Başka biri parolanızı biliyor: parolanızı hemen değiştirin. Bu kod olmadan giriş yapamaz.</p>
</div>'),
    ('44000000-0000-0000-0024-000000000004', '43000000-0000-0000-0000-000000000024', N'fr', N'Votre code de connexion',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Votre code pour terminer la connexion</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Quelqu''un a saisi votre mot de passe pour se connecter à votre compte {{ Platform.Name }} et a demandé un code pour terminer. Si c''est vous, saisissez le code ci-dessous sur la page de connexion. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Détails de la demande</p>
    <p class="notice-text">Date : {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />Origine : {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Si ce n''est pas vous</p>
    <p class="notice-text">Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Quelqu''un d''autre connaît votre mot de passe : changez-le dès maintenant. Sans ce code, il ne peut pas se connecter.</p>
</div>'),
    ('44000000-0000-0000-0024-000000000005', '43000000-0000-0000-0000-000000000024', N'zh', N'您的登录验证码',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>完成登录的验证码</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">有人输入了您的密码以登录您的 {{ Platform.Name }} 账户，并请求验证码以完成登录。如果是您本人，请在登录页面输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">请求详情</p>
    <p class="notice-text">时间：{{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />来源：{{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">如果不是您本人</p>
    <p class="notice-text">请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。他人已知道您的密码：请立即修改密码。没有此验证码，对方无法登录。</p>
</div>'),
    ('44000000-0000-0000-0024-000000000006', '43000000-0000-0000-0000-000000000024', N'ur', N'آپ کا سائن اِن کوڈ',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>سائن اِن مکمل کرنے کا کوڈ</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">کسی نے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرنے کے لیے آپ کا پاس ورڈ درج کیا ہے اور سائن اِن مکمل کرنے کے لیے کوڈ مانگا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ سائن اِن صفحے پر درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">درخواست کی تفصیلات</p>
    <p class="notice-text">وقت: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />کہاں سے: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر یہ آپ نہیں ہیں</p>
    <p class="notice-text">کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ کسی اور کو آپ کا پاس ورڈ معلوم ہے: ابھی اپنا پاس ورڈ تبدیل کریں۔ اس کوڈ کے بغیر وہ سائن اِن نہیں کر سکتا۔</p>
</div>'),
    ('44000000-0000-0000-0024-000000000007', '43000000-0000-0000-0000-000000000024', N'fa', N'کد ورود شما',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>کد شما برای تکمیل ورود</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">کسی رمز عبور شما را برای ورود به حساب‌تان در {{ Platform.Name }} وارد کرده و برای تکمیل ورود، کدی خواسته است. اگر خودتان هستید، کد زیر را در صفحهٔ ورود وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">جزئیات درخواست</p>
    <p class="notice-text">زمان: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />از نشانی: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر شما نبودید</p>
    <p class="notice-text">کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. شخص دیگری رمز عبور شما را می‌داند: همین حالا آن را تغییر دهید. بدون این کد، او نمی‌تواند وارد شود.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000024'
    WHERE [Id] = '42000000-0000-0000-0000-000000000024';

    PRINT 'Created two-factor-email-code template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-email-code template already exists';
END
GO
-- ============================================================
-- Template 24, version 2: two-factor-email-code, worded per purpose (S24)
--
-- Version 1 words every code as a sign-in code. The same sender also emails the
-- code that switches the emailed code on ("enrollment"), the one that switches
-- it off or lets an authenticator app take its place ("switch-off"), and the
-- one that restores an account waiting for deletion ("deletion-recovery"): the
-- Purpose variable says which, and each gets its own subject, heading and lead.
-- A code a signed-in session asked for says so in its "if this was not you"
-- block: someone is signed in, enter the code nowhere, change the password and
-- tell the administrator. A sign-in code, or an unknown purpose, keeps version
-- 1's text exactly ({% else %}).
--
-- Published only while the seeded version 1 is the published one: a version an
-- administrator wrote and published stays published. The version number is the
-- next free one, so a version an administrator added is never collided with.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000024')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0002-000000000024')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0002-000000000024', '42000000-0000-0000-0000-000000000024',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'Worded per purpose: sign-in, codes by email on or off, account recovery (S24)', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000024';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0002-0024-000000000001', '43000000-0000-0000-0002-000000000024', N'en', N'{% case Purpose %}{% when "enrollment" %}Your code to turn on sign-in codes by email{% when "switch-off" %}Your code to change your second sign-in step{% when "deletion-recovery" %}Your code to restore your account{% else %}Your sign-in code{% endcase %}',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% case Purpose %}{% when "enrollment" %}Your code to turn on sign-in codes by email{% when "switch-off" %}Your code to turn off sign-in codes by email{% when "deletion-recovery" %}Your code to restore your account{% else %}Your code to finish signing in{% endcase %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}Someone signed in to your {{ Platform.Name }} account asked to turn on sign-in codes by email. If it is you, enter the code below in your account''s security settings. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% when "switch-off" %}Someone signed in to your {{ Platform.Name }} account asked to turn off sign-in codes by email, or to replace them with an authenticator app. If it is you, enter the code below in your account''s security settings. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% when "deletion-recovery" %}Someone entered your password to restore your {{ Platform.Name }} account, which is waiting to be deleted, and asked for a code to finish. If it is you, enter the code below on the account recovery page. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% else %}Someone entered your password to sign in to your {{ Platform.Name }} account and asked for a code to finish. If it is you, enter the code below on the sign-in page. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Request details</p>
    <p class="notice-text">When: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />From: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">If this was not you</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}Someone who is signed in to your account asked for this code. Do not enter it anywhere, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Change your password now, and tell your administrator.{% when "switch-off" %}Someone who is signed in to your account asked for this code. Do not enter it anywhere, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Change your password now, and tell your administrator.{% else %}Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Someone else knows your password: change it now. Without this code they cannot sign in.{% endcase %}</p>
</div>'),
    ('44000000-0000-0002-0024-000000000002', '43000000-0000-0000-0002-000000000024', N'ar', N'{% case Purpose %}{% when "enrollment" %}رمز تفعيل رموز الدخول بالبريد في حسابك{% when "switch-off" %}رمز تغيير الخطوة الثانية لدخولك{% when "deletion-recovery" %}رمز استعادة حسابك{% else %}رمز إكمال تسجيل الدخول إلى حسابك{% endcase %}',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% case Purpose %}{% when "enrollment" %}رمزك لتفعيل رموز الدخول بالبريد{% when "switch-off" %}رمزك لإيقاف رموز الدخول بالبريد{% when "deletion-recovery" %}رمزك لاستعادة حسابك{% else %}رمزك لإكمال تسجيل الدخول{% endcase %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}طلب شخصٌ مسجَّل الدخول إلى حسابك على {{ Platform.Name }} تفعيلَ رموز الدخول بالبريد. فإن كنت أنت، فأدخل الرمز أدناه في إعدادات الأمان بحسابك. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% when "switch-off" %}طلب شخصٌ مسجَّل الدخول إلى حسابك على {{ Platform.Name }} إيقافَ رموز الدخول بالبريد، أو استبدالَ تطبيق مصادقة بها. فإن كنت أنت، فأدخل الرمز أدناه في إعدادات الأمان بحسابك. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% when "deletion-recovery" %}أدخل أحدهم كلمة مرور حسابك على {{ Platform.Name }} لاستعادته، وهو في انتظار الحذف، وطلب رمزًا لإكمال ذلك. فإن كنت أنت، فأدخل الرمز أدناه في صفحة استعادة الحساب. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% else %}أدخل أحدهم كلمة مرور حسابك على {{ Platform.Name }} لتسجيل الدخول، وطلب رمزًا لإكماله. فإن كنت أنت، فأدخل الرمز أدناه في صفحة تسجيل الدخول. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل الطلب</p>
    <p class="notice-text">الوقت: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />من العنوان: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">إن لم تكن أنت</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}طلب هذا الرمزَ شخصٌ مسجَّل الدخول إلى حسابك. لا تُدخله في أي مكان، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. غيّر كلمة مرورك الآن، وأبلغ مسؤول النظام.{% when "switch-off" %}طلب هذا الرمزَ شخصٌ مسجَّل الدخول إلى حسابك. لا تُدخله في أي مكان، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. غيّر كلمة مرورك الآن، وأبلغ مسؤول النظام.{% else %}لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. فشخص آخر يعرف كلمة مرورك: غيّرها الآن. ولن يستطيع تسجيل الدخول بدون هذا الرمز.{% endcase %}</p>
</div>'),
    ('44000000-0000-0002-0024-000000000003', '43000000-0000-0000-0002-000000000024', N'tr', N'{% case Purpose %}{% when "enrollment" %}E-postayla giriş kodlarını açma kodunuz{% when "switch-off" %}İkinci giriş adımınızı değiştirme kodunuz{% when "deletion-recovery" %}Hesabınızı geri yükleme kodunuz{% else %}Giriş kodunuz{% endcase %}',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% case Purpose %}{% when "enrollment" %}E-postayla giriş kodlarını açma kodunuz{% when "switch-off" %}E-postayla giriş kodlarını kapatma kodunuz{% when "deletion-recovery" %}Hesabınızı geri yükleme kodunuz{% else %}Girişi tamamlama kodunuz{% endcase %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}{{ Platform.Name }} hesabınızda oturum açmış biri, e-postayla giriş kodlarının açılmasını istedi. Bu sizseniz, aşağıdaki kodu hesabınızın güvenlik ayarlarına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% when "switch-off" %}{{ Platform.Name }} hesabınızda oturum açmış biri, e-postayla giriş kodlarının kapatılmasını ya da bir kimlik doğrulama uygulamasıyla değiştirilmesini istedi. Bu sizseniz, aşağıdaki kodu hesabınızın güvenlik ayarlarına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% when "deletion-recovery" %}Biri, silinmeyi bekleyen {{ Platform.Name }} hesabınızı geri yüklemek için parolanızı girdi ve işlemi tamamlamak için bir kod istedi. Bu sizseniz, aşağıdaki kodu hesap kurtarma sayfasına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% else %}Biri {{ Platform.Name }} hesabınıza giriş yapmak için parolanızı girdi ve girişi tamamlamak için bir kod istedi. Bu sizseniz, aşağıdaki kodu giriş sayfasına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">İstek ayrıntıları</p>
    <p class="notice-text">Zaman: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />Nereden: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Bu siz değilseniz</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}Bu kodu hesabınızda oturum açmış biri istedi. Kodu hiçbir yere girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Parolanızı hemen değiştirin ve yöneticinize haber verin.{% when "switch-off" %}Bu kodu hesabınızda oturum açmış biri istedi. Kodu hiçbir yere girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Parolanızı hemen değiştirin ve yöneticinize haber verin.{% else %}Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Başka biri parolanızı biliyor: parolanızı hemen değiştirin. Bu kod olmadan giriş yapamaz.{% endcase %}</p>
</div>'),
    ('44000000-0000-0002-0024-000000000004', '43000000-0000-0000-0002-000000000024', N'fr', N'{% case Purpose %}{% when "enrollment" %}Votre code pour activer les codes de connexion par e-mail{% when "switch-off" %}Votre code pour modifier votre deuxième étape de connexion{% when "deletion-recovery" %}Votre code pour restaurer votre compte{% else %}Votre code de connexion{% endcase %}',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% case Purpose %}{% when "enrollment" %}Votre code pour activer les codes de connexion par e-mail{% when "switch-off" %}Votre code pour désactiver les codes de connexion par e-mail{% when "deletion-recovery" %}Votre code pour restaurer votre compte{% else %}Votre code pour terminer la connexion{% endcase %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}Une personne connectée à votre compte {{ Platform.Name }} a demandé à activer les codes de connexion par e-mail. Si c''est vous, saisissez le code ci-dessous dans les paramètres de sécurité de votre compte. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% when "switch-off" %}Une personne connectée à votre compte {{ Platform.Name }} a demandé à désactiver les codes de connexion par e-mail, ou à les remplacer par une application d''authentification. Si c''est vous, saisissez le code ci-dessous dans les paramètres de sécurité de votre compte. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% when "deletion-recovery" %}Quelqu''un a saisi votre mot de passe pour restaurer votre compte {{ Platform.Name }}, en attente de suppression, et a demandé un code pour terminer. Si c''est vous, saisissez le code ci-dessous sur la page de récupération du compte. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% else %}Quelqu''un a saisi votre mot de passe pour se connecter à votre compte {{ Platform.Name }} et a demandé un code pour terminer. Si c''est vous, saisissez le code ci-dessous sur la page de connexion. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Détails de la demande</p>
    <p class="notice-text">Date : {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />Origine : {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Si ce n''est pas vous</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}Une personne connectée à votre compte a demandé ce code. Ne le saisissez nulle part et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Changez votre mot de passe dès maintenant et prévenez votre administrateur.{% when "switch-off" %}Une personne connectée à votre compte a demandé ce code. Ne le saisissez nulle part et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Changez votre mot de passe dès maintenant et prévenez votre administrateur.{% else %}Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Quelqu''un d''autre connaît votre mot de passe : changez-le dès maintenant. Sans ce code, il ne peut pas se connecter.{% endcase %}</p>
</div>'),
    ('44000000-0000-0002-0024-000000000005', '43000000-0000-0000-0002-000000000024', N'zh', N'{% case Purpose %}{% when "enrollment" %}您的验证码：开启邮件登录验证码{% when "switch-off" %}您的验证码：更改第二步登录验证{% when "deletion-recovery" %}您的验证码：恢复您的账户{% else %}您的登录验证码{% endcase %}',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% case Purpose %}{% when "enrollment" %}开启邮件登录验证码所需的验证码{% when "switch-off" %}关闭邮件登录验证码所需的验证码{% when "deletion-recovery" %}恢复账户所需的验证码{% else %}完成登录的验证码{% endcase %}</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}已登录您的 {{ Platform.Name }} 账户的某人请求开启邮件登录验证码。如果是您本人，请在账户的安全设置中输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% when "switch-off" %}已登录您的 {{ Platform.Name }} 账户的某人请求关闭邮件登录验证码，或改用身份验证器应用。如果是您本人，请在账户的安全设置中输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% when "deletion-recovery" %}有人输入了您的密码，以恢复您正在等待删除的 {{ Platform.Name }} 账户，并请求验证码以完成操作。如果是您本人，请在账户恢复页面输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% else %}有人输入了您的密码以登录您的 {{ Platform.Name }} 账户，并请求验证码以完成登录。如果是您本人，请在登录页面输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">请求详情</p>
    <p class="notice-text">时间：{{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />来源：{{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">如果不是您本人</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}请求此验证码的是已登录您账户的人。请不要在任何地方输入它，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。请立即修改密码，并通知您的管理员。{% when "switch-off" %}请求此验证码的是已登录您账户的人。请不要在任何地方输入它，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。请立即修改密码，并通知您的管理员。{% else %}请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。他人已知道您的密码：请立即修改密码。没有此验证码，对方无法登录。{% endcase %}</p>
</div>'),
    ('44000000-0000-0002-0024-000000000006', '43000000-0000-0000-0002-000000000024', N'ur', N'{% case Purpose %}{% when "enrollment" %}ای میل سے سائن اِن کوڈ آن کرنے کا آپ کا کوڈ{% when "switch-off" %}سائن اِن کا دوسرا مرحلہ بدلنے کا آپ کا کوڈ{% when "deletion-recovery" %}اپنا اکاؤنٹ بحال کرنے کا آپ کا کوڈ{% else %}آپ کا سائن اِن کوڈ{% endcase %}',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% case Purpose %}{% when "enrollment" %}ای میل سے سائن اِن کوڈ آن کرنے کا کوڈ{% when "switch-off" %}ای میل سے سائن اِن کوڈ بند کرنے کا کوڈ{% when "deletion-recovery" %}اکاؤنٹ بحال کرنے کا کوڈ{% else %}سائن اِن مکمل کرنے کا کوڈ{% endcase %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کسی شخص نے ای میل سے سائن اِن کوڈ آن کرنے کی درخواست کی ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اپنے اکاؤنٹ کی سیکیورٹی سیٹنگز میں درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% when "switch-off" %}آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کسی شخص نے ای میل سے سائن اِن کوڈ بند کرنے، یا ان کی جگہ تصدیقی ایپ لگانے کی درخواست کی ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اپنے اکاؤنٹ کی سیکیورٹی سیٹنگز میں درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% when "deletion-recovery" %}کسی نے حذف کے انتظار میں موجود آپ کا {{ Platform.Name }} اکاؤنٹ بحال کرنے کے لیے آپ کا پاس ورڈ درج کیا ہے اور اسے مکمل کرنے کے لیے کوڈ مانگا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اکاؤنٹ بحالی کے صفحے پر درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% else %}کسی نے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرنے کے لیے آپ کا پاس ورڈ درج کیا ہے اور سائن اِن مکمل کرنے کے لیے کوڈ مانگا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ سائن اِن صفحے پر درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">درخواست کی تفصیلات</p>
    <p class="notice-text">وقت: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />کہاں سے: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر یہ آپ نہیں ہیں</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}یہ کوڈ آپ کے اکاؤنٹ میں سائن اِن کسی شخص نے مانگا ہے۔ اسے کہیں بھی درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ ابھی اپنا پاس ورڈ تبدیل کریں اور اپنے منتظم کو اطلاع دیں۔{% when "switch-off" %}یہ کوڈ آپ کے اکاؤنٹ میں سائن اِن کسی شخص نے مانگا ہے۔ اسے کہیں بھی درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ ابھی اپنا پاس ورڈ تبدیل کریں اور اپنے منتظم کو اطلاع دیں۔{% else %}کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ کسی اور کو آپ کا پاس ورڈ معلوم ہے: ابھی اپنا پاس ورڈ تبدیل کریں۔ اس کوڈ کے بغیر وہ سائن اِن نہیں کر سکتا۔{% endcase %}</p>
</div>'),
    ('44000000-0000-0002-0024-000000000007', '43000000-0000-0000-0002-000000000024', N'fa', N'{% case Purpose %}{% when "enrollment" %}کد شما برای روشن کردن کدهای ورود ایمیلی{% when "switch-off" %}کد شما برای تغییر مرحلهٔ دوم ورود{% when "deletion-recovery" %}کد شما برای بازیابی حساب‌تان{% else %}کد ورود شما{% endcase %}',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% case Purpose %}{% when "enrollment" %}کد شما برای روشن کردن کدهای ورود ایمیلی{% when "switch-off" %}کد شما برای خاموش کردن کدهای ورود ایمیلی{% when "deletion-recovery" %}کد شما برای بازیابی حساب‌تان{% else %}کد شما برای تکمیل ورود{% endcase %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}کسی که به حساب شما در {{ Platform.Name }} وارد شده است، درخواست روشن کردن کدهای ورود ایمیلی را داده است. اگر خودتان هستید، کد زیر را در تنظیمات امنیتی حساب‌تان وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% when "switch-off" %}کسی که به حساب شما در {{ Platform.Name }} وارد شده است، درخواست خاموش کردن کدهای ورود ایمیلی یا جایگزینی آن‌ها با یک برنامهٔ احراز هویت را داده است. اگر خودتان هستید، کد زیر را در تنظیمات امنیتی حساب‌تان وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% when "deletion-recovery" %}کسی رمز عبور شما را برای بازیابی حساب‌تان در {{ Platform.Name }} که در انتظار حذف است وارد کرده و برای تکمیل آن، کدی خواسته است. اگر خودتان هستید، کد زیر را در صفحهٔ بازیابی حساب وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% else %}کسی رمز عبور شما را برای ورود به حساب‌تان در {{ Platform.Name }} وارد کرده و برای تکمیل ورود، کدی خواسته است. اگر خودتان هستید، کد زیر را در صفحهٔ ورود وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">جزئیات درخواست</p>
    <p class="notice-text">زمان: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />از نشانی: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر شما نبودید</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}این کد را کسی خواسته است که به حساب شما وارد شده است. آن را هیچ‌جا وارد نکنید و با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. همین حالا رمز عبور خود را تغییر دهید و به مدیر سیستم اطلاع دهید.{% when "switch-off" %}این کد را کسی خواسته است که به حساب شما وارد شده است. آن را هیچ‌جا وارد نکنید و با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. همین حالا رمز عبور خود را تغییر دهید و به مدیر سیستم اطلاع دهید.{% else %}کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. شخص دیگری رمز عبور شما را می‌داند: همین حالا آن را تغییر دهید. بدون این کد، او نمی‌تواند وارد شود.{% endcase %}</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0002-000000000024'
    WHERE [Id] = '42000000-0000-0000-0000-000000000024'
      AND [PublishedVersionId] = '43000000-0000-0000-0000-000000000024';

    PRINT 'Created two-factor-email-code template version 2 (7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-email-code template version 2 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 24, version 3: two-factor-email-code, a code to confirm it is you
--
-- Version 2 with one more purpose: the code a signed-in person asks for in the
-- window that proves them again before a change to their security settings, with
-- no new sign-in ("reauthentication"). Its "if this was not you" block says someone
-- is signed in and to end the sessions the owner does not recognise. It does not say
-- to change the password: the accounts that receive this code as their first proof
-- have none. Every other purpose keeps version 2's text exactly.
--
-- Published only while the seeded version 2 is the published one: a version an
-- administrator wrote and published stays published. The version number is the
-- next free one, so a version an administrator added is never collided with.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000024')
   AND NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplateVersions] WHERE [Id] = '43000000-0000-0000-0003-000000000024')
BEGIN
    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    SELECT '43000000-0000-0000-0003-000000000024', '42000000-0000-0000-0000-000000000024',
           ISNULL(MAX([VersionNumber]), 0) + 1, N'One more purpose: a code to confirm it is you, with no new sign-in', GETUTCDATE(), @SystemUserId
    FROM [dbo].[NotificationTemplateVersions]
    WHERE [TemplateId] = '42000000-0000-0000-0000-000000000024';

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0003-0024-000000000001', '43000000-0000-0000-0003-000000000024', N'en', N'{% case Purpose %}{% when "enrollment" %}Your code to turn on sign-in codes by email{% when "switch-off" %}Your code to change your second sign-in step{% when "deletion-recovery" %}Your code to restore your account{% when "reauthentication" %}Your code to confirm it is you{% else %}Your sign-in code{% endcase %}',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>{% case Purpose %}{% when "enrollment" %}Your code to turn on sign-in codes by email{% when "switch-off" %}Your code to turn off sign-in codes by email{% when "deletion-recovery" %}Your code to restore your account{% when "reauthentication" %}Your code to confirm it is you{% else %}Your code to finish signing in{% endcase %}</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}Someone signed in to your {{ Platform.Name }} account asked to turn on sign-in codes by email. If it is you, enter the code below in your account''s security settings. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% when "switch-off" %}Someone signed in to your {{ Platform.Name }} account asked to turn off sign-in codes by email, or to replace them with an authenticator app. If it is you, enter the code below in your account''s security settings. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% when "deletion-recovery" %}Someone entered your password to restore your {{ Platform.Name }} account, which is waiting to be deleted, and asked for a code to finish. If it is you, enter the code below on the account recovery page. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% when "reauthentication" %}Someone signed in to your {{ Platform.Name }} account asked to confirm it is them before changing a security setting. If it is you, enter the code below in the window that asked for it. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% else %}Someone entered your password to sign in to your {{ Platform.Name }} account and asked for a code to finish. If it is you, enter the code below on the sign-in page. It expires in {{ ExpirationMinutes }} minutes, and a newer code replaces it.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Request details</p>
    <p class="notice-text">When: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />From: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">If this was not you</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}Someone who is signed in to your account asked for this code. Do not enter it anywhere, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Change your password now, and tell your administrator.{% when "switch-off" %}Someone who is signed in to your account asked for this code. Do not enter it anywhere, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Change your password now, and tell your administrator.{% when "reauthentication" %}Someone who is signed in to your account asked for this code. Do not enter it anywhere, and never share it with anyone — {{ Platform.Name }} will never ask you for it. End the sessions you do not recognise in your account, and tell your administrator.{% else %}Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Someone else knows your password: change it now. Without this code they cannot sign in.{% endcase %}</p>
</div>'),
    ('44000000-0000-0003-0024-000000000002', '43000000-0000-0000-0003-000000000024', N'ar', N'{% case Purpose %}{% when "enrollment" %}رمز تفعيل رموز الدخول بالبريد في حسابك{% when "switch-off" %}رمز تغيير الخطوة الثانية لدخولك{% when "deletion-recovery" %}رمز استعادة حسابك{% when "reauthentication" %}رمز تأكيد هويتك{% else %}رمز إكمال تسجيل الدخول إلى حسابك{% endcase %}',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>{% case Purpose %}{% when "enrollment" %}رمزك لتفعيل رموز الدخول بالبريد{% when "switch-off" %}رمزك لإيقاف رموز الدخول بالبريد{% when "deletion-recovery" %}رمزك لاستعادة حسابك{% when "reauthentication" %}رمزك لتأكيد هويتك{% else %}رمزك لإكمال تسجيل الدخول{% endcase %}</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}طلب شخصٌ مسجَّل الدخول إلى حسابك على {{ Platform.Name }} تفعيلَ رموز الدخول بالبريد. فإن كنت أنت، فأدخل الرمز أدناه في إعدادات الأمان بحسابك. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% when "switch-off" %}طلب شخصٌ مسجَّل الدخول إلى حسابك على {{ Platform.Name }} إيقافَ رموز الدخول بالبريد، أو استبدالَ تطبيق مصادقة بها. فإن كنت أنت، فأدخل الرمز أدناه في إعدادات الأمان بحسابك. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% when "deletion-recovery" %}أدخل أحدهم كلمة مرور حسابك على {{ Platform.Name }} لاستعادته، وهو في انتظار الحذف، وطلب رمزًا لإكمال ذلك. فإن كنت أنت، فأدخل الرمز أدناه في صفحة استعادة الحساب. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% when "reauthentication" %}طلب شخصٌ مسجَّل الدخول إلى حسابك على {{ Platform.Name }} تأكيدَ هويته قبل تغيير إعداد أمني. فإن كنت أنت، فأدخل الرمز أدناه في النافذة التي طلبته. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% else %}أدخل أحدهم كلمة مرور حسابك على {{ Platform.Name }} لتسجيل الدخول، وطلب رمزًا لإكماله. فإن كنت أنت، فأدخل الرمز أدناه في صفحة تسجيل الدخول. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة، ويحلّ محلّه أيّ رمز أحدث منه.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">تفاصيل الطلب</p>
    <p class="notice-text">الوقت: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />من العنوان: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">إن لم تكن أنت</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}طلب هذا الرمزَ شخصٌ مسجَّل الدخول إلى حسابك. لا تُدخله في أي مكان، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. غيّر كلمة مرورك الآن، وأبلغ مسؤول النظام.{% when "switch-off" %}طلب هذا الرمزَ شخصٌ مسجَّل الدخول إلى حسابك. لا تُدخله في أي مكان، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. غيّر كلمة مرورك الآن، وأبلغ مسؤول النظام.{% when "reauthentication" %}طلب هذا الرمزَ شخصٌ مسجَّل الدخول إلى حسابك. لا تُدخله في أي مكان، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. أنهِ من حسابك الجلسات التي لا تعرفها، وأبلغ مسؤول النظام.{% else %}لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. فشخص آخر يعرف كلمة مرورك: غيّرها الآن. ولن يستطيع تسجيل الدخول بدون هذا الرمز.{% endcase %}</p>
</div>'),
    ('44000000-0000-0003-0024-000000000003', '43000000-0000-0000-0003-000000000024', N'tr', N'{% case Purpose %}{% when "enrollment" %}E-postayla giriş kodlarını açma kodunuz{% when "switch-off" %}İkinci giriş adımınızı değiştirme kodunuz{% when "deletion-recovery" %}Hesabınızı geri yükleme kodunuz{% when "reauthentication" %}Siz olduğunuzu doğrulama kodunuz{% else %}Giriş kodunuz{% endcase %}',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>{% case Purpose %}{% when "enrollment" %}E-postayla giriş kodlarını açma kodunuz{% when "switch-off" %}E-postayla giriş kodlarını kapatma kodunuz{% when "deletion-recovery" %}Hesabınızı geri yükleme kodunuz{% when "reauthentication" %}Siz olduğunuzu doğrulama kodunuz{% else %}Girişi tamamlama kodunuz{% endcase %}</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}{{ Platform.Name }} hesabınızda oturum açmış biri, e-postayla giriş kodlarının açılmasını istedi. Bu sizseniz, aşağıdaki kodu hesabınızın güvenlik ayarlarına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% when "switch-off" %}{{ Platform.Name }} hesabınızda oturum açmış biri, e-postayla giriş kodlarının kapatılmasını ya da bir kimlik doğrulama uygulamasıyla değiştirilmesini istedi. Bu sizseniz, aşağıdaki kodu hesabınızın güvenlik ayarlarına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% when "deletion-recovery" %}Biri, silinmeyi bekleyen {{ Platform.Name }} hesabınızı geri yüklemek için parolanızı girdi ve işlemi tamamlamak için bir kod istedi. Bu sizseniz, aşağıdaki kodu hesap kurtarma sayfasına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% when "reauthentication" %}{{ Platform.Name }} hesabınızda oturum açmış biri, bir güvenlik ayarını değiştirmeden önce kendisini doğrulamak istedi. Bu sizseniz, aşağıdaki kodu onu isteyen pencereye girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% else %}Biri {{ Platform.Name }} hesabınıza giriş yapmak için parolanızı girdi ve girişi tamamlamak için bir kod istedi. Bu sizseniz, aşağıdaki kodu giriş sayfasına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar ve daha yeni bir kod bu kodun yerini alır.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">İstek ayrıntıları</p>
    <p class="notice-text">Zaman: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />Nereden: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Bu siz değilseniz</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}Bu kodu hesabınızda oturum açmış biri istedi. Kodu hiçbir yere girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Parolanızı hemen değiştirin ve yöneticinize haber verin.{% when "switch-off" %}Bu kodu hesabınızda oturum açmış biri istedi. Kodu hiçbir yere girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Parolanızı hemen değiştirin ve yöneticinize haber verin.{% when "reauthentication" %}Bu kodu hesabınızda oturum açmış biri istedi. Kodu hiçbir yere girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Tanımadığınız oturumları hesabınızdan sonlandırın ve yöneticinize haber verin.{% else %}Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Başka biri parolanızı biliyor: parolanızı hemen değiştirin. Bu kod olmadan giriş yapamaz.{% endcase %}</p>
</div>'),
    ('44000000-0000-0003-0024-000000000004', '43000000-0000-0000-0003-000000000024', N'fr', N'{% case Purpose %}{% when "enrollment" %}Votre code pour activer les codes de connexion par e-mail{% when "switch-off" %}Votre code pour modifier votre deuxième étape de connexion{% when "deletion-recovery" %}Votre code pour restaurer votre compte{% when "reauthentication" %}Votre code pour confirmer que c''est bien vous{% else %}Votre code de connexion{% endcase %}',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>{% case Purpose %}{% when "enrollment" %}Votre code pour activer les codes de connexion par e-mail{% when "switch-off" %}Votre code pour désactiver les codes de connexion par e-mail{% when "deletion-recovery" %}Votre code pour restaurer votre compte{% when "reauthentication" %}Votre code pour confirmer que c''est bien vous{% else %}Votre code pour terminer la connexion{% endcase %}</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}Une personne connectée à votre compte {{ Platform.Name }} a demandé à activer les codes de connexion par e-mail. Si c''est vous, saisissez le code ci-dessous dans les paramètres de sécurité de votre compte. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% when "switch-off" %}Une personne connectée à votre compte {{ Platform.Name }} a demandé à désactiver les codes de connexion par e-mail, ou à les remplacer par une application d''authentification. Si c''est vous, saisissez le code ci-dessous dans les paramètres de sécurité de votre compte. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% when "deletion-recovery" %}Quelqu''un a saisi votre mot de passe pour restaurer votre compte {{ Platform.Name }}, en attente de suppression, et a demandé un code pour terminer. Si c''est vous, saisissez le code ci-dessous sur la page de récupération du compte. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% when "reauthentication" %}Une personne connectée à votre compte {{ Platform.Name }} a demandé à confirmer son identité avant de modifier un paramètre de sécurité. Si c''est vous, saisissez le code ci-dessous dans la fenêtre qui l''a demandé. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% else %}Quelqu''un a saisi votre mot de passe pour se connecter à votre compte {{ Platform.Name }} et a demandé un code pour terminer. Si c''est vous, saisissez le code ci-dessous sur la page de connexion. Il expirera dans {{ ExpirationMinutes }} minutes, et un code plus récent le remplace.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Détails de la demande</p>
    <p class="notice-text">Date : {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />Origine : {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">Si ce n''est pas vous</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}Une personne connectée à votre compte a demandé ce code. Ne le saisissez nulle part et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Changez votre mot de passe dès maintenant et prévenez votre administrateur.{% when "switch-off" %}Une personne connectée à votre compte a demandé ce code. Ne le saisissez nulle part et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Changez votre mot de passe dès maintenant et prévenez votre administrateur.{% when "reauthentication" %}Une personne connectée à votre compte a demandé ce code. Ne le saisissez nulle part et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Mettez fin depuis votre compte aux sessions que vous ne reconnaissez pas et prévenez votre administrateur.{% else %}Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Quelqu''un d''autre connaît votre mot de passe : changez-le dès maintenant. Sans ce code, il ne peut pas se connecter.{% endcase %}</p>
</div>'),
    ('44000000-0000-0003-0024-000000000005', '43000000-0000-0000-0003-000000000024', N'zh', N'{% case Purpose %}{% when "enrollment" %}您的验证码：开启邮件登录验证码{% when "switch-off" %}您的验证码：更改第二步登录验证{% when "deletion-recovery" %}您的验证码：恢复您的账户{% when "reauthentication" %}您的验证码：确认是您本人{% else %}您的登录验证码{% endcase %}',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>{% case Purpose %}{% when "enrollment" %}开启邮件登录验证码所需的验证码{% when "switch-off" %}关闭邮件登录验证码所需的验证码{% when "deletion-recovery" %}恢复账户所需的验证码{% when "reauthentication" %}确认是您本人所需的验证码{% else %}完成登录的验证码{% endcase %}</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}已登录您的 {{ Platform.Name }} 账户的某人请求开启邮件登录验证码。如果是您本人，请在账户的安全设置中输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% when "switch-off" %}已登录您的 {{ Platform.Name }} 账户的某人请求关闭邮件登录验证码，或改用身份验证器应用。如果是您本人，请在账户的安全设置中输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% when "deletion-recovery" %}有人输入了您的密码，以恢复您正在等待删除的 {{ Platform.Name }} 账户，并请求验证码以完成操作。如果是您本人，请在账户恢复页面输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% when "reauthentication" %}已登录您的 {{ Platform.Name }} 账户的某人请求在更改安全设置前确认身份。如果是您本人，请在请求此验证码的窗口中输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% else %}有人输入了您的密码以登录您的 {{ Platform.Name }} 账户，并请求验证码以完成登录。如果是您本人，请在登录页面输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效，更新的验证码会取代它。{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">请求详情</p>
    <p class="notice-text">时间：{{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />来源：{{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">如果不是您本人</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}请求此验证码的是已登录您账户的人。请不要在任何地方输入它，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。请立即修改密码，并通知您的管理员。{% when "switch-off" %}请求此验证码的是已登录您账户的人。请不要在任何地方输入它，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。请立即修改密码，并通知您的管理员。{% when "reauthentication" %}请求此验证码的是已登录您账户的人。请不要在任何地方输入它，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。请在账户中结束您不认识的会话，并通知您的管理员。{% else %}请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。他人已知道您的密码：请立即修改密码。没有此验证码，对方无法登录。{% endcase %}</p>
</div>'),
    ('44000000-0000-0003-0024-000000000006', '43000000-0000-0000-0003-000000000024', N'ur', N'{% case Purpose %}{% when "enrollment" %}ای میل سے سائن اِن کوڈ آن کرنے کا آپ کا کوڈ{% when "switch-off" %}سائن اِن کا دوسرا مرحلہ بدلنے کا آپ کا کوڈ{% when "deletion-recovery" %}اپنا اکاؤنٹ بحال کرنے کا آپ کا کوڈ{% when "reauthentication" %}آپ کی شناخت کی تصدیق کا کوڈ{% else %}آپ کا سائن اِن کوڈ{% endcase %}',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>{% case Purpose %}{% when "enrollment" %}ای میل سے سائن اِن کوڈ آن کرنے کا کوڈ{% when "switch-off" %}ای میل سے سائن اِن کوڈ بند کرنے کا کوڈ{% when "deletion-recovery" %}اکاؤنٹ بحال کرنے کا کوڈ{% when "reauthentication" %}آپ کی شناخت کی تصدیق کا کوڈ{% else %}سائن اِن مکمل کرنے کا کوڈ{% endcase %}</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کسی شخص نے ای میل سے سائن اِن کوڈ آن کرنے کی درخواست کی ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اپنے اکاؤنٹ کی سیکیورٹی سیٹنگز میں درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% when "switch-off" %}آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کسی شخص نے ای میل سے سائن اِن کوڈ بند کرنے، یا ان کی جگہ تصدیقی ایپ لگانے کی درخواست کی ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اپنے اکاؤنٹ کی سیکیورٹی سیٹنگز میں درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% when "deletion-recovery" %}کسی نے حذف کے انتظار میں موجود آپ کا {{ Platform.Name }} اکاؤنٹ بحال کرنے کے لیے آپ کا پاس ورڈ درج کیا ہے اور اسے مکمل کرنے کے لیے کوڈ مانگا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اکاؤنٹ بحالی کے صفحے پر درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% when "reauthentication" %}آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کسی شخص نے سیکیورٹی سیٹنگ بدلنے سے پہلے اپنی شناخت کی تصدیق کی درخواست کی ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ اس ونڈو میں درج کریں جس نے اسے مانگا ہے۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% else %}کسی نے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرنے کے لیے آپ کا پاس ورڈ درج کیا ہے اور سائن اِن مکمل کرنے کے لیے کوڈ مانگا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ سائن اِن صفحے پر درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی، اور نیا کوڈ اس کی جگہ لے لیتا ہے۔{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">درخواست کی تفصیلات</p>
    <p class="notice-text">وقت: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />کہاں سے: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر یہ آپ نہیں ہیں</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}یہ کوڈ آپ کے اکاؤنٹ میں سائن اِن کسی شخص نے مانگا ہے۔ اسے کہیں بھی درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ ابھی اپنا پاس ورڈ تبدیل کریں اور اپنے منتظم کو اطلاع دیں۔{% when "switch-off" %}یہ کوڈ آپ کے اکاؤنٹ میں سائن اِن کسی شخص نے مانگا ہے۔ اسے کہیں بھی درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ ابھی اپنا پاس ورڈ تبدیل کریں اور اپنے منتظم کو اطلاع دیں۔{% when "reauthentication" %}یہ کوڈ آپ کے اکاؤنٹ میں سائن اِن کسی شخص نے مانگا ہے۔ اسے کہیں بھی درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ جن سیشنز کو آپ نہیں پہچانتے انہیں اپنے اکاؤنٹ سے ختم کریں اور اپنے منتظم کو اطلاع دیں۔{% else %}کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ کسی اور کو آپ کا پاس ورڈ معلوم ہے: ابھی اپنا پاس ورڈ تبدیل کریں۔ اس کوڈ کے بغیر وہ سائن اِن نہیں کر سکتا۔{% endcase %}</p>
</div>'),
    ('44000000-0000-0003-0024-000000000007', '43000000-0000-0000-0003-000000000024', N'fa', N'{% case Purpose %}{% when "enrollment" %}کد شما برای روشن کردن کدهای ورود ایمیلی{% when "switch-off" %}کد شما برای تغییر مرحلهٔ دوم ورود{% when "deletion-recovery" %}کد شما برای بازیابی حساب‌تان{% when "reauthentication" %}کد شما برای تأیید هویت{% else %}کد ورود شما{% endcase %}',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>{% case Purpose %}{% when "enrollment" %}کد شما برای روشن کردن کدهای ورود ایمیلی{% when "switch-off" %}کد شما برای خاموش کردن کدهای ورود ایمیلی{% when "deletion-recovery" %}کد شما برای بازیابی حساب‌تان{% when "reauthentication" %}کد شما برای تأیید هویت{% else %}کد شما برای تکمیل ورود{% endcase %}</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% case Purpose %}{% when "enrollment" %}کسی که به حساب شما در {{ Platform.Name }} وارد شده است، درخواست روشن کردن کدهای ورود ایمیلی را داده است. اگر خودتان هستید، کد زیر را در تنظیمات امنیتی حساب‌تان وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% when "switch-off" %}کسی که به حساب شما در {{ Platform.Name }} وارد شده است، درخواست خاموش کردن کدهای ورود ایمیلی یا جایگزینی آن‌ها با یک برنامهٔ احراز هویت را داده است. اگر خودتان هستید، کد زیر را در تنظیمات امنیتی حساب‌تان وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% when "deletion-recovery" %}کسی رمز عبور شما را برای بازیابی حساب‌تان در {{ Platform.Name }} که در انتظار حذف است وارد کرده و برای تکمیل آن، کدی خواسته است. اگر خودتان هستید، کد زیر را در صفحهٔ بازیابی حساب وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% when "reauthentication" %}کسی که به حساب شما در {{ Platform.Name }} وارد شده است، پیش از تغییر یک تنظیم امنیتی درخواست تأیید هویت داده است. اگر خودتان هستید، کد زیر را در پنجره‌ای که آن را خواسته است وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% else %}کسی رمز عبور شما را برای ورود به حساب‌تان در {{ Platform.Name }} وارد کرده و برای تکمیل ورود، کدی خواسته است. اگر خودتان هستید، کد زیر را در صفحهٔ ورود وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود و هر کد جدیدتر جای آن را می‌گیرد.{% endcase %}</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">جزئیات درخواست</p>
    <p class="notice-text">زمان: {{ RequestedAt }}{% if IpAddress and IpAddress != "" %}<br />از نشانی: {{ IpAddress }}{% endif %}</p>
</div>
<div class="notice">
    <p class="notice-title">اگر شما نبودید</p>
    <p class="notice-text">{% case Purpose %}{% when "enrollment" %}این کد را کسی خواسته است که به حساب شما وارد شده است. آن را هیچ‌جا وارد نکنید و با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. همین حالا رمز عبور خود را تغییر دهید و به مدیر سیستم اطلاع دهید.{% when "switch-off" %}این کد را کسی خواسته است که به حساب شما وارد شده است. آن را هیچ‌جا وارد نکنید و با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. همین حالا رمز عبور خود را تغییر دهید و به مدیر سیستم اطلاع دهید.{% when "reauthentication" %}این کد را کسی خواسته است که به حساب شما وارد شده است. آن را هیچ‌جا وارد نکنید و با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. نشست‌هایی را که نمی‌شناسید از حساب خود پایان دهید و به مدیر سیستم اطلاع دهید.{% else %}کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. شخص دیگری رمز عبور شما را می‌داند: همین حالا آن را تغییر دهید. بدون این کد، او نمی‌تواند وارد شود.{% endcase %}</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0003-000000000024'
    WHERE [Id] = '42000000-0000-0000-0000-000000000024'
      AND [PublishedVersionId] = '43000000-0000-0000-0002-000000000024';

    PRINT 'Created two-factor-email-code template version 3 (7 translations)';
END
ELSE
BEGIN
    PRINT 'two-factor-email-code template version 3 already exists, or the template does not';
END
GO

-- ============================================================
-- Template 25: email-sign-in-code (global, Email channel, OI-215)
--
-- The code an existing account enters to sign in by email. Sent when someone
-- types the address on the sign-in page and chooses the code; the page says the
-- same thing for every address. A reader who did not ask for it learns only
-- that someone typed their address: without the code nobody signs in this way.
-- No link: a code message is read, never clicked, and the subject carries no
-- code. UserName is the address when the account has no name.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000025')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000025', '40000000-0000-0000-0000-000000000025', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000025', '42000000-0000-0000-0000-000000000025', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0025-000000000001', '43000000-0000-0000-0000-000000000025', N'en', N'Your sign-in code',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Your code to sign in</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">Someone asked to sign in to your {{ Platform.Name }} account with a code sent to this address. If it is you, enter the code below on the sign-in page. It expires in {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">If this was not you</p>
    <p class="notice-text">Do not enter the code, and never share it with anyone — {{ Platform.Name }} will never ask you for it. Without this code nobody can sign in this way, so you can ignore this email.</p>
</div>'),
    ('44000000-0000-0000-0025-000000000002', '43000000-0000-0000-0000-000000000025', N'ar', N'رمز الدخول إلى حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>رمزك لتسجيل الدخول</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">طلب أحدهم الدخول إلى حسابك على {{ Platform.Name }} برمز يصل إلى هذا العنوان. فإن كنت أنت، فأدخل الرمز أدناه في صفحة تسجيل الدخول. تنتهي صلاحيته خلال {{ ExpirationMinutes }} دقيقة.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">إن لم تكن أنت</p>
    <p class="notice-text">لا تُدخل الرمز، ولا تشاركه مع أي شخص — لن يطلبه منك فريق {{ Platform.Name }} أبدًا. ولا يستطيع أحد الدخول بهذه الطريقة بدون هذا الرمز، فلك أن تتجاهل هذه الرسالة.</p>
</div>'),
    ('44000000-0000-0000-0025-000000000003', '43000000-0000-0000-0000-000000000025', N'tr', N'Giriş kodunuz',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Giriş kodunuz</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">Biri {{ Platform.Name }} hesabınıza bu adrese gönderilen bir kodla giriş yapmak istedi. Bu sizseniz, aşağıdaki kodu giriş sayfasına girin. Kodun süresi {{ ExpirationMinutes }} dakika içinde dolar.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Bu siz değilseniz</p>
    <p class="notice-text">Kodu girmeyin ve kimseyle paylaşmayın — {{ Platform.Name }} bu kodu sizden asla istemez. Bu kod olmadan kimse bu yolla giriş yapamaz; bu e-postayı yok sayabilirsiniz.</p>
</div>'),
    ('44000000-0000-0000-0025-000000000004', '43000000-0000-0000-0000-000000000025', N'fr', N'Votre code de connexion',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Votre code pour vous connecter</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">Quelqu''un a demandé à se connecter à votre compte {{ Platform.Name }} avec un code envoyé à cette adresse. Si c''est vous, saisissez le code ci-dessous sur la page de connexion. Il expirera dans {{ ExpirationMinutes }} minutes.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">Si ce n''est pas vous</p>
    <p class="notice-text">Ne saisissez pas le code et ne le partagez avec personne — {{ Platform.Name }} ne vous le demandera jamais. Sans ce code, personne ne peut se connecter de cette façon : vous pouvez ignorer cet e-mail.</p>
</div>'),
    ('44000000-0000-0000-0025-000000000005', '43000000-0000-0000-0000-000000000025', N'zh', N'您的登录验证码',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>您的登录验证码</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">有人请求使用发送到此地址的验证码登录您的 {{ Platform.Name }} 账户。如果是您本人，请在登录页面输入以下验证码。验证码将在 {{ ExpirationMinutes }} 分钟后失效。</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">如果不是您本人</p>
    <p class="notice-text">请不要输入此验证码，也不要透露给任何人 — {{ Platform.Name }} 绝不会向您索要。没有此验证码，任何人都无法以这种方式登录，您可以忽略这封邮件。</p>
</div>'),
    ('44000000-0000-0000-0025-000000000006', '43000000-0000-0000-0000-000000000025', N'ur', N'آپ کا سائن اِن کوڈ',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>سائن اِن کرنے کا آپ کا کوڈ</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">کسی نے اس پتے پر بھیجے گئے کوڈ کے ذریعے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کرنا چاہا ہے۔ اگر یہ آپ ہیں تو نیچے دیا گیا کوڈ سائن اِن صفحے پر درج کریں۔ اس کی میعاد {{ ExpirationMinutes }} منٹ میں ختم ہو جائے گی۔</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">اگر یہ آپ نہیں ہیں</p>
    <p class="notice-text">کوڈ درج نہ کریں اور نہ کسی کے ساتھ شیئر کریں — {{ Platform.Name }} آپ سے یہ کوڈ کبھی نہیں مانگے گا۔ اس کوڈ کے بغیر کوئی اس طرح سائن اِن نہیں کر سکتا، اس لیے آپ یہ ای میل نظرانداز کر سکتے ہیں۔</p>
</div>'),
    ('44000000-0000-0000-0025-000000000007', '43000000-0000-0000-0000-000000000025', N'fa', N'کد ورود شما',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>کد شما برای ورود</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">کسی خواسته است با کدی که به این نشانی فرستاده می‌شود به حساب شما در {{ Platform.Name }} وارد شود. اگر خودتان هستید، کد زیر را در صفحهٔ ورود وارد کنید. این کد تا {{ ExpirationMinutes }} دقیقه دیگر منقضی می‌شود.</p>
<div class="code-container">
    <div class="otp-code">{{ OtpCode }}</div>
</div>
<div class="notice">
    <p class="notice-title">اگر شما نبودید</p>
    <p class="notice-text">کد را وارد نکنید و آن را با هیچ‌کس در میان نگذارید — {{ Platform.Name }} هرگز این کد را از شما نمی‌خواهد. بدون این کد هیچ‌کس نمی‌تواند از این راه وارد شود، پس می‌توانید این ایمیل را نادیده بگیرید.</p>
</div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000025'
    WHERE [Id] = '42000000-0000-0000-0000-000000000025';

    PRINT 'Created email-sign-in-code template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'email-sign-in-code template already exists';
END
GO

-- ============================================================
-- Template 26: sign-in-no-account (global, Email channel, OI-215)
--
-- Sent instead of a code when someone asks to sign in by email with an address
-- that has no account here while new accounts cannot be created. An ordinary
-- notice: nothing was created and no code was sent. No greeting by name: there
-- is nobody to greet. The button goes to the ordinary sign-in page.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000026')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000026', '40000000-0000-0000-0000-000000000026', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000026', '42000000-0000-0000-0000-000000000026', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0026-000000000001', '43000000-0000-0000-0000-000000000026', N'en', N'A sign-in was attempted with your email address',
N'<div class="header">
    <p class="eyebrow">Account notice</p>
    <h1>There is no account with this address</h1>
</div>
<p class="message">Hello,</p>
<p class="message">Someone — perhaps you — just asked to sign in to {{ Platform.Name }} with this email address. There is no account with this address here, and new accounts cannot be created right now, so no code was sent and nothing was created.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">If you have an account under another address, sign in with that one. If you were invited, use the link in your invitation.</p>
<p class="message">If this was not you, no action is required.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Sign in</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0026-000000000002', '43000000-0000-0000-0000-000000000026', N'ar', N'محاولة دخول بعنوان بريدك الإلكتروني',
N'<div class="header">
    <p class="eyebrow">إشعار الحساب</p>
    <h1>لا يوجد حساب بهذا العنوان</h1>
</div>
<p class="message">مرحبًا،</p>
<p class="message">طلب أحدهم — وقد تكون أنت — الدخول إلى {{ Platform.Name }} بعنوان البريد هذا. ولا يوجد هنا حساب بهذا العنوان، ولا يمكن إنشاء حسابات جديدة الآن، فلم يُرسل أي رمز ولم يُنشأ أي شيء.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">إن كان لك حساب بعنوان آخر، فادخل به. وإن تلقّيت دعوة، فاستعمل الرابط الموجود فيها.</p>
<p class="message">إن لم تكن أنت، فلا يلزمك أي إجراء.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">تسجيل الدخول</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط إلى متصفحك:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0026-000000000003', '43000000-0000-0000-0000-000000000026', N'tr', N'E-posta adresinizle giriş denendi',
N'<div class="header">
    <p class="eyebrow">Hesap bildirimi</p>
    <h1>Bu adresle bir hesap yok</h1>
</div>
<p class="message">Merhaba,</p>
<p class="message">Biri — belki siz — bu e-posta adresiyle {{ Platform.Name }} hizmetine giriş yapmak istedi. Burada bu adresle bir hesap yok ve şu anda yeni hesap oluşturulamıyor; bu yüzden kod gönderilmedi ve hiçbir şey oluşturulmadı.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">Başka bir adresle hesabınız varsa onunla giriş yapın. Davet edildiyseniz davetinizdeki bağlantıyı kullanın.</p>
<p class="message">Bu siz değilseniz herhangi bir işlem yapmanız gerekmez.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Giriş yap</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0026-000000000004', '43000000-0000-0000-0000-000000000026', N'fr', N'Une connexion a été tentée avec votre adresse e-mail',
N'<div class="header">
    <p class="eyebrow">Avis de compte</p>
    <h1>Aucun compte n''utilise cette adresse</h1>
</div>
<p class="message">Bonjour,</p>
<p class="message">Quelqu''un — peut-être vous — vient de demander à se connecter à {{ Platform.Name }} avec cette adresse e-mail. Aucun compte n''utilise cette adresse ici, et il n''est pas possible de créer de nouveaux comptes pour le moment : aucun code n''a donc été envoyé et rien n''a été créé.</p>
<div class="notice">
    <p class="notice-title">Date</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">Si vous avez un compte sous une autre adresse, connectez-vous avec celle-ci. Si vous avez été invité, utilisez le lien de votre invitation.</p>
<p class="message">Si ce n''était pas vous, aucune action n''est nécessaire.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Se connecter</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0026-000000000005', '43000000-0000-0000-0000-000000000026', N'zh', N'有人尝试使用您的电子邮件地址登录',
N'<div class="header">
    <p class="eyebrow">账户通知</p>
    <h1>没有使用此地址的账户</h1>
</div>
<p class="message">您好，</p>
<p class="message">有人（可能是您）刚刚请求使用此电子邮件地址登录 {{ Platform.Name }}。此处没有使用该地址的账户，且目前无法创建新账户，因此未发送任何验证码，也未创建任何内容。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">如果您使用其他地址注册了账户，请使用该地址登录。如果您收到了邀请，请使用邀请中的链接。</p>
<p class="message">如果不是您本人，无需采取任何操作。</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">登录</a>
</div>
<p class="link-fallback">如果按钮无效，请将此链接复制到浏览器中：</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0026-000000000006', '43000000-0000-0000-0000-000000000026', N'ur', N'آپ کے ای میل پتے سے سائن اِن کی کوشش کی گئی',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی اطلاع</p>
    <h1>اس پتے کا کوئی اکاؤنٹ نہیں ہے</h1>
</div>
<p class="message">السلام علیکم،</p>
<p class="message">کسی نے — شاید آپ نے — ابھی اس ای میل پتے سے {{ Platform.Name }} میں سائن اِن کرنا چاہا ہے۔ یہاں اس پتے کا کوئی اکاؤنٹ نہیں ہے، اور اس وقت نئے اکاؤنٹ نہیں بنائے جا سکتے، اس لیے کوئی کوڈ نہیں بھیجا گیا اور کچھ نہیں بنایا گیا۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">اگر آپ کا اکاؤنٹ کسی دوسرے پتے پر ہے تو اسی سے سائن اِن کریں۔ اگر آپ کو دعوت ملی ہے تو دعوت میں دیا گیا لنک استعمال کریں۔</p>
<p class="message">اگر یہ آپ نہیں تھے تو کسی کارروائی کی ضرورت نہیں۔</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">سائن اِن</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>'),
    ('44000000-0000-0000-0026-000000000007', '43000000-0000-0000-0000-000000000026', N'fa', N'تلاش برای ورود با نشانی ایمیل شما',
N'<div class="header">
    <p class="eyebrow">اطلاعیهٔ حساب</p>
    <h1>حسابی با این نشانی وجود ندارد</h1>
</div>
<p class="message">سلام،</p>
<p class="message">کسی — شاید خود شما — همین حالا خواسته است با این نشانی ایمیل به {{ Platform.Name }} وارد شود. اینجا حسابی با این نشانی وجود ندارد و اکنون نمی‌توان حساب تازه ساخت؛ پس هیچ کدی فرستاده نشد و چیزی ساخته نشد.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ AttemptedAt }}</p>
</div>
<p class="message">اگر با نشانی دیگری حساب دارید، با همان وارد شوید. اگر دعوت‌نامه دریافت کرده‌اید، از پیوند داخل آن استفاده کنید.</p>
<p class="message">اگر شما نبودید، لازم نیست کاری انجام دهید.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">ورود</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000026'
    WHERE [Id] = '42000000-0000-0000-0000-000000000026';

    PRINT 'Created sign-in-no-account template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'sign-in-no-account template already exists';
END
GO

-- ============================================================
-- Template 27: password-removed (global, Email channel, OI-215)
--
-- Tells the owner that the account's password was removed by them (Reason
-- owner). The template's other branch, set-before-address-proven, is no longer
-- reached: confirming an address keeps the password (owner, 2026-12-21), and a
-- published version is not rewritten. From then on the account signs in with a
-- code sent to this address. The button goes to the ordinary security page, never
-- a one-click undo.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000027')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000027', '40000000-0000-0000-0000-000000000027', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000027', '42000000-0000-0000-0000-000000000027', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0027-000000000001', '43000000-0000-0000-0000-000000000027', N'en', N'Your password was removed',
N'<div class="header">
    <p class="eyebrow">Account security</p>
    <h1>Your password was removed</h1>
</div>
<p class="message">Hello {{ UserName }},</p>
<p class="message">{% if Reason == "set-before-address-proven" %}Someone signed in to your {{ Platform.Name }} account with a code sent to this address, which confirmed the address for the first time. The account had a password that was set before anyone had proven this address, so that password was removed and the account''s other sign-ins were ended.{% else %}The password on your {{ Platform.Name }} account was removed, and your other devices were signed out.{% endif %} From now on you sign in with a code sent to this address. You can add a password again from your security settings.</p>
<div class="notice">
    <p class="notice-title">When</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">If that was you, there is nothing else to do.</p>
<p class="message">If it was not, someone else can read this mailbox or is signed in to your account. Secure your email account first, then review your security settings.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Review your security settings</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0027-000000000002', '43000000-0000-0000-0000-000000000027', N'ar', N'أُزيلت كلمة مرور حسابك',
N'<div class="header">
    <p class="eyebrow">أمان الحساب</p>
    <h1>أُزيلت كلمة مرور حسابك</h1>
</div>
<p class="message">مرحبًا {{ UserName }}،</p>
<p class="message">{% if Reason == "set-before-address-proven" %}دخل أحدهم إلى حسابك على {{ Platform.Name }} برمز وصل إلى هذا العنوان، فتأكّد العنوان بذلك لأول مرة. وكانت للحساب كلمة مرور وُضعت قبل أن يُثبت أحدٌ ملكية هذا العنوان، فأُزيلت، وأُنهيت جلسات الدخول الأخرى للحساب.{% else %}أُزيلت كلمة مرور حسابك على {{ Platform.Name }}، وسُجِّل خروجك من أجهزتك الأخرى.{% endif %} ومن الآن تدخل إلى حسابك برمز يصل إلى هذا العنوان. ويمكنك إضافة كلمة مرور من جديد من إعدادات الأمان.</p>
<div class="notice">
    <p class="notice-title">الوقت</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">إن كنت أنت، فلا شيء آخر عليك.</p>
<p class="message">وإن لم تكن أنت، فشخص آخر يستطيع قراءة هذا البريد أو قد دخل إلى حسابك. أمِّن حساب بريدك أولًا، ثم راجع إعدادات الأمان.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">مراجعة إعدادات الأمان</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط إلى متصفحك:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0027-000000000003', '43000000-0000-0000-0000-000000000027', N'tr', N'Parolanız kaldırıldı',
N'<div class="header">
    <p class="eyebrow">Hesap güvenliği</p>
    <h1>Parolanız kaldırıldı</h1>
</div>
<p class="message">Merhaba {{ UserName }},</p>
<p class="message">{% if Reason == "set-before-address-proven" %}Biri {{ Platform.Name }} hesabınıza bu adrese gönderilen bir kodla giriş yaptı ve bu, adresi ilk kez doğruladı. Hesapta, bu adresin sahibi henüz kanıtlanmadan önce belirlenmiş bir parola vardı; bu parola kaldırıldı ve hesabın diğer oturumları sonlandırıldı.{% else %}{{ Platform.Name }} hesabınızın parolası kaldırıldı ve diğer cihazlarınızda oturumunuz kapatıldı.{% endif %} Bundan sonra bu adrese gönderilen bir kodla giriş yaparsınız. Güvenlik ayarlarınızdan yeniden parola ekleyebilirsiniz.</p>
<div class="notice">
    <p class="notice-title">Zaman</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">Bunu siz yaptıysanız başka bir şey yapmanız gerekmez.</p>
<p class="message">Siz yapmadıysanız, başka biri bu posta kutusunu okuyabiliyor veya hesabınızda oturum açmış. Önce e-posta hesabınızı güvenceye alın, ardından güvenlik ayarlarınızı gözden geçirin.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Güvenlik ayarlarınızı gözden geçirin</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0027-000000000004', '43000000-0000-0000-0000-000000000027', N'fr', N'Votre mot de passe a été supprimé',
N'<div class="header">
    <p class="eyebrow">Sécurité du compte</p>
    <h1>Votre mot de passe a été supprimé</h1>
</div>
<p class="message">Bonjour {{ UserName }},</p>
<p class="message">{% if Reason == "set-before-address-proven" %}Quelqu''un s''est connecté à votre compte {{ Platform.Name }} avec un code envoyé à cette adresse, ce qui a confirmé l''adresse pour la première fois. Le compte avait un mot de passe défini avant que quiconque ait prouvé posséder cette adresse : ce mot de passe a été supprimé et les autres connexions du compte ont été fermées.{% else %}Le mot de passe de votre compte {{ Platform.Name }} a été supprimé, et vous avez été déconnecté de vos autres appareils.{% endif %} Désormais, vous vous connectez avec un code envoyé à cette adresse. Vous pouvez à nouveau ajouter un mot de passe depuis vos paramètres de sécurité.</p>
<div class="notice">
    <p class="notice-title">Date</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">Si c''était vous, vous n''avez rien d''autre à faire.</p>
<p class="message">Sinon, quelqu''un d''autre peut lire cette boîte de réception ou est connecté à votre compte. Sécurisez d''abord votre compte de messagerie, puis vérifiez vos paramètres de sécurité.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">Vérifier vos paramètres de sécurité</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0027-000000000005', '43000000-0000-0000-0000-000000000027', N'zh', N'您的密码已被删除',
N'<div class="header">
    <p class="eyebrow">账户安全</p>
    <h1>您的密码已被删除</h1>
</div>
<p class="message">您好 {{ UserName }}，</p>
<p class="message">{% if Reason == "set-before-address-proven" %}有人使用发送到此地址的验证码登录了您的 {{ Platform.Name }} 账户，这是该地址首次得到确认。该账户此前有一个在任何人证明拥有此地址之前设置的密码，因此该密码已被删除，账户的其他登录也已结束。{% else %}您的 {{ Platform.Name }} 账户的密码已被删除，您在其他设备上的登录已退出。{% endif %} 从现在起，您将使用发送到此地址的验证码登录。您可以在安全设置中重新添加密码。</p>
<div class="notice">
    <p class="notice-title">时间</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">如果是您本人操作，则无需执行其他操作。</p>
<p class="message">如果不是您本人，说明有人能够读取此邮箱或已登录您的账户。请先保护您的电子邮件账户，然后检查您的安全设置。</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">检查您的安全设置</a>
</div>
<p class="link-fallback">如果按钮无效，请将此链接复制到浏览器中：</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0027-000000000006', '43000000-0000-0000-0000-000000000027', N'ur', N'آپ کا پاس ورڈ ہٹا دیا گیا',
N'<div class="header">
    <p class="eyebrow">اکاؤنٹ کی حفاظت</p>
    <h1>آپ کا پاس ورڈ ہٹا دیا گیا</h1>
</div>
<p class="message">السلام علیکم {{ UserName }}،</p>
<p class="message">{% if Reason == "set-before-address-proven" %}کسی نے اس پتے پر بھیجے گئے کوڈ سے آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن کیا، جس سے یہ پتہ پہلی بار تصدیق ہوا۔ اکاؤنٹ کا ایک پاس ورڈ تھا جو اس پتے کی ملکیت ثابت ہونے سے پہلے رکھا گیا تھا، اس لیے وہ پاس ورڈ ہٹا دیا گیا اور اکاؤنٹ کے دوسرے سائن اِن ختم کر دیے گئے۔{% else %}آپ کے {{ Platform.Name }} اکاؤنٹ کا پاس ورڈ ہٹا دیا گیا ہے، اور آپ کے دوسرے آلات سے سائن آؤٹ کر دیا گیا ہے۔{% endif %} اب سے آپ اس پتے پر بھیجے گئے کوڈ سے سائن اِن کریں گے۔ آپ اپنی سیکیورٹی ترتیبات سے دوبارہ پاس ورڈ شامل کر سکتے ہیں۔</p>
<div class="notice">
    <p class="notice-title">وقت</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">اگر یہ آپ نے کیا تھا تو مزید کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر نہیں، تو کوئی اور یہ میل باکس پڑھ سکتا ہے یا آپ کے اکاؤنٹ میں سائن اِن ہے۔ پہلے اپنا ای میل اکاؤنٹ محفوظ کریں، پھر اپنی سیکیورٹی ترتیبات کا جائزہ لیں۔</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">اپنی سیکیورٹی ترتیبات کا جائزہ لیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>'),
    ('44000000-0000-0000-0027-000000000007', '43000000-0000-0000-0000-000000000027', N'fa', N'رمز عبور شما حذف شد',
N'<div class="header">
    <p class="eyebrow">امنیت حساب</p>
    <h1>رمز عبور شما حذف شد</h1>
</div>
<p class="message">سلام {{ UserName }}،</p>
<p class="message">{% if Reason == "set-before-address-proven" %}کسی با کدی که به این نشانی فرستاده شد به حساب شما در {{ Platform.Name }} وارد شد و به این ترتیب نشانی برای نخستین بار تأیید شد. حساب رمز عبوری داشت که پیش از آنکه کسی مالکیت این نشانی را ثابت کند تعیین شده بود؛ آن رمز عبور حذف شد و ورودهای دیگر حساب پایان یافت.{% else %}رمز عبور حساب شما در {{ Platform.Name }} حذف شد و از دستگاه‌های دیگرتان خارج شدید.{% endif %} از این پس با کدی که به این نشانی فرستاده می‌شود وارد می‌شوید. می‌توانید از تنظیمات امنیتی دوباره رمز عبور اضافه کنید.</p>
<div class="notice">
    <p class="notice-title">زمان</p>
    <p class="notice-text">{{ RemovedAt }}</p>
</div>
<p class="message">اگر خودتان بودید، کار دیگری لازم نیست.</p>
<p class="message">اگر نه، شخص دیگری می‌تواند این صندوق ایمیل را بخواند یا به حساب شما وارد شده است. ابتدا حساب ایمیل خود را ایمن کنید، سپس تنظیمات امنیتی را بازبینی کنید.</p>
<div class="button-container">
    <a class="button" href="{{ ManageSecurityLink }}">بازبینی تنظیمات امنیتی</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود کپی کنید:</p>
<div class="link-box"><a href="{{ ManageSecurityLink }}">{{ ManageSecurityLink }}</a></div>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000027'
    WHERE [Id] = '42000000-0000-0000-0000-000000000027';

    PRINT 'Created password-removed template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'password-removed template already exists';
END
GO

-- ============================================================
-- Template 28: unusual-sign-in (global, Email channel, S25)
--
-- Sent under Risk:Mode = Notify in place of the sign-in's new-device notice. Says
-- what was unusual, one line per reason (the reasons are booleans), and where the
-- sign-in came from. The wrong-passwords reason says only that wrong passwords were
-- entered: anyone who knows the address can cause it. The country, network, address,
-- device and time are each isolated in their own run (dir="auto"), never forced to
-- left-to-right; a name DB-IP does not know leaves its line out. The subject names no
-- value from the IP data. One link only, the ordinary password-reset page, and DB-IP's
-- attribution (CC BY 4.0) in every language.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000028')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000028', '40000000-0000-0000-0000-000000000028', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000028', '42000000-0000-0000-0000-000000000028', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0028-000000000001', '43000000-0000-0000-0000-000000000028', N'en', N'Unusual sign-in to your account',
N'<div class="header">
    <p class="eyebrow">Security alert</p>
    <h1>Unusual sign-in to your account</h1>
</div>
<p class="message">Hello <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">Your {{ Platform.Name }} account was just signed into, and this sign-in was not like your recent ones.</p>
<div class="notice">
    <p class="notice-title">What was unusual</p>
    {% if NewCountry %}<p class="notice-text">It came from a country this account has not signed in from recently.</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">It came from a new device, on a network this account has not used recently.</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">Wrong passwords were entered for this account just before it.</p>{% endif %}
    {% if Dormant %}<p class="notice-text">This account had not been used for a long time before it.</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">Sign-in details</p>
    <p class="notice-text">{% if CountryName %}Country: <span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}Network: <span dir="auto">{{ NetworkName }}</span><br />{% endif %}IP address: <span dir="auto">{{ IpAddress }}</span><br />Device: <span dir="auto">{{ DeviceName }}</span><br />When: <span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">If this was you, there is nothing to do.</p>
<p class="message">If it was not, change your password now. That signs out every device.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Change your password</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">The country and network come from <a href="https://db-ip.com">IP Geolocation by DB-IP</a>, under <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a>.</p>'),
    ('44000000-0000-0000-0028-000000000002', '43000000-0000-0000-0000-000000000028', N'ar', N'تسجيل دخول غير معتاد إلى حسابك',
N'<div class="header">
    <p class="eyebrow">تنبيه أمني</p>
    <h1>تسجيل دخول غير معتاد إلى حسابك</h1>
</div>
<p class="message">مرحبًا <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">تم تسجيل الدخول للتو إلى حسابك في {{ Platform.Name }}، ولم يكن هذا الدخول مثل عمليات دخولك الأخيرة.</p>
<div class="notice">
    <p class="notice-title">ما الذي كان غير معتاد</p>
    {% if NewCountry %}<p class="notice-text">جاء من بلدٍ لم يُسجَّل الدخول إلى هذا الحساب منه مؤخرًا.</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">جاء من جهازٍ جديد، على شبكةٍ لم يستخدمها هذا الحساب مؤخرًا.</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">أُدخلت كلمات مرور خاطئة لهذا الحساب قبله مباشرةً.</p>{% endif %}
    {% if Dormant %}<p class="notice-text">لم يُستخدم هذا الحساب منذ مدة طويلة قبله.</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">تفاصيل تسجيل الدخول</p>
    <p class="notice-text">{% if CountryName %}البلد: <span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}الشبكة: <span dir="auto">{{ NetworkName }}</span><br />{% endif %}عنوان IP: <span dir="auto">{{ IpAddress }}</span><br />الجهاز: <span dir="auto">{{ DeviceName }}</span><br />الوقت: <span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">إن كان هذا أنت، فلا شيء عليك فعله.</p>
<p class="message">وإن لم يكن، فغيّر كلمة مرورك الآن؛ ذلك يُخرج كل الأجهزة من الحساب.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">تغيير كلمة المرور</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">يأتي البلد والشبكة من <a href="https://db-ip.com">IP Geolocation by DB-IP</a> بموجب ترخيص <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a>.</p>'),
    ('44000000-0000-0000-0028-000000000003', '43000000-0000-0000-0000-000000000028', N'tr', N'Hesabınızda olağan dışı oturum açma',
N'<div class="header">
    <p class="eyebrow">Güvenlik uyarısı</p>
    <h1>Hesabınızda olağan dışı oturum açma</h1>
</div>
<p class="message">Merhaba <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">{{ Platform.Name }} hesabınızda az önce oturum açıldı ve bu oturum açma son oturum açmalarınıza benzemiyordu.</p>
<div class="notice">
    <p class="notice-title">Olağan dışı olan</p>
    {% if NewCountry %}<p class="notice-text">Bu hesabın son zamanlarda oturum açmadığı bir ülkeden geldi.</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">Bu hesabın son zamanlarda kullanmadığı bir ağdaki yeni bir cihazdan geldi.</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">Hemen öncesinde bu hesap için hatalı parolalar girildi.</p>{% endif %}
    {% if Dormant %}<p class="notice-text">Bu hesap öncesinde uzun süredir kullanılmıyordu.</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">Oturum ayrıntıları</p>
    <p class="notice-text">{% if CountryName %}Ülke: <span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}Ağ: <span dir="auto">{{ NetworkName }}</span><br />{% endif %}IP adresi: <span dir="auto">{{ IpAddress }}</span><br />Cihaz: <span dir="auto">{{ DeviceName }}</span><br />Zaman: <span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">Bu sizseniz yapmanız gereken bir şey yok.</p>
<p class="message">Siz değilseniz parolanızı hemen değiştirin. Bu, tüm cihazlardaki oturumları kapatır.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Parolanızı değiştirin</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı kopyalayıp tarayıcınıza yapıştırın:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">Ülke ve ağ bilgisi, <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a> lisansıyla <a href="https://db-ip.com">IP Geolocation by DB-IP</a> verilerinden gelir.</p>'),
    ('44000000-0000-0000-0028-000000000004', '43000000-0000-0000-0000-000000000028', N'fr', N'Connexion inhabituelle à votre compte',
N'<div class="header">
    <p class="eyebrow">Alerte de sécurité</p>
    <h1>Connexion inhabituelle à votre compte</h1>
</div>
<p class="message">Bonjour <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">Une connexion vient d''avoir lieu sur votre compte {{ Platform.Name }}, et elle ne ressemblait pas à vos connexions récentes.</p>
<div class="notice">
    <p class="notice-title">Ce qui était inhabituel</p>
    {% if NewCountry %}<p class="notice-text">Elle venait d''un pays depuis lequel ce compte ne s''est pas connecté récemment.</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">Elle venait d''un nouvel appareil, sur un réseau que ce compte n''a pas utilisé récemment.</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">Des mots de passe erronés ont été saisis pour ce compte juste avant.</p>{% endif %}
    {% if Dormant %}<p class="notice-text">Ce compte n''avait pas été utilisé depuis longtemps.</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">Détails de la connexion</p>
    <p class="notice-text">{% if CountryName %}Pays : <span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}Réseau : <span dir="auto">{{ NetworkName }}</span><br />{% endif %}Adresse IP : <span dir="auto">{{ IpAddress }}</span><br />Appareil : <span dir="auto">{{ DeviceName }}</span><br />Date : <span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">S''il s''agit de vous, vous n''avez rien à faire.</p>
<p class="message">Sinon, changez votre mot de passe maintenant. Cela déconnecte tous les appareils.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">Changer votre mot de passe</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">Le pays et le réseau proviennent de <a href="https://db-ip.com">IP Geolocation by DB-IP</a>, sous licence <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a>.</p>'),
    ('44000000-0000-0000-0028-000000000005', '43000000-0000-0000-0000-000000000028', N'zh', N'您的账户有一次异常登录',
N'<div class="header">
    <p class="eyebrow">安全提醒</p>
    <h1>您的账户有一次异常登录</h1>
</div>
<p class="message">您好 <span dir="auto">{{ UserName }}</span>，</p>
<p class="message">您的 {{ Platform.Name }} 账户刚刚完成了一次登录，这次登录与您近期的登录不同。</p>
<div class="notice">
    <p class="notice-title">异常之处</p>
    {% if NewCountry %}<p class="notice-text">登录来自该账户近期未曾登录过的国家。</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">登录来自一台新设备，所在网络是该账户近期未使用过的。</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">在此之前不久，该账户被输入过错误的密码。</p>{% endif %}
    {% if Dormant %}<p class="notice-text">在此之前，该账户已很长时间未被使用。</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">登录详情</p>
    <p class="notice-text">{% if CountryName %}国家：<span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}网络：<span dir="auto">{{ NetworkName }}</span><br />{% endif %}IP 地址：<span dir="auto">{{ IpAddress }}</span><br />设备：<span dir="auto">{{ DeviceName }}</span><br />时间：<span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">如果是您本人，无需任何操作。</p>
<p class="message">如果不是，请立即修改密码。这会退出所有设备的登录。</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">修改密码</a>
</div>
<p class="link-fallback">如果按钮无法使用，请复制此链接到浏览器打开：</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">国家和网络信息来自 <a href="https://db-ip.com">IP Geolocation by DB-IP</a>，依据 <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a> 许可使用。</p>'),
    ('44000000-0000-0000-0028-000000000006', '43000000-0000-0000-0000-000000000028', N'ur', N'آپ کے اکاؤنٹ میں غیر معمولی سائن اِن',
N'<div class="header">
    <p class="eyebrow">سیکیورٹی انتباہ</p>
    <h1>آپ کے اکاؤنٹ میں غیر معمولی سائن اِن</h1>
</div>
<p class="message">سلام <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">ابھی آپ کے {{ Platform.Name }} اکاؤنٹ میں سائن اِن ہوا ہے، اور یہ سائن اِن آپ کے حالیہ سائن اِنز جیسا نہیں تھا۔</p>
<div class="notice">
    <p class="notice-title">کیا غیر معمولی تھا</p>
    {% if NewCountry %}<p class="notice-text">یہ ایسے ملک سے ہوا جہاں سے اس اکاؤنٹ میں حال ہی میں سائن اِن نہیں ہوا۔</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">یہ ایک نئے آلے سے، ایسے نیٹ ورک پر ہوا جو اس اکاؤنٹ نے حال ہی میں استعمال نہیں کیا۔</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">اس سے ذرا پہلے اس اکاؤنٹ کے لیے غلط پاس ورڈ درج کیے گئے۔</p>{% endif %}
    {% if Dormant %}<p class="notice-text">اس سے پہلے یہ اکاؤنٹ کافی عرصے سے استعمال نہیں ہوا تھا۔</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">سائن اِن کی تفصیلات</p>
    <p class="notice-text">{% if CountryName %}ملک: <span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}نیٹ ورک: <span dir="auto">{{ NetworkName }}</span><br />{% endif %}آئی پی پتہ: <span dir="auto">{{ IpAddress }}</span><br />آلہ: <span dir="auto">{{ DeviceName }}</span><br />وقت: <span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">اگر یہ آپ تھے تو کچھ کرنے کی ضرورت نہیں۔</p>
<p class="message">اگر یہ آپ نہیں تھے تو ابھی اپنا پاس ورڈ تبدیل کریں۔ اس سے تمام آلات سے سائن آؤٹ ہو جائے گا۔</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">پاس ورڈ تبدیل کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک کاپی کرکے اپنے براؤزر میں کھولیں:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">ملک اور نیٹ ورک <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a> کے تحت <a href="https://db-ip.com">IP Geolocation by DB-IP</a> سے لیے گئے ہیں۔</p>'),
    ('44000000-0000-0000-0028-000000000007', '43000000-0000-0000-0000-000000000028', N'fa', N'ورود غیرعادی به حساب شما',
N'<div class="header">
    <p class="eyebrow">هشدار امنیتی</p>
    <h1>ورود غیرعادی به حساب شما</h1>
</div>
<p class="message">سلام <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">هم‌اکنون به حساب {{ Platform.Name }} شما ورودی انجام شد و این ورود شبیه ورودهای اخیر شما نبود.</p>
<div class="notice">
    <p class="notice-title">چه چیزی غیرعادی بود</p>
    {% if NewCountry %}<p class="notice-text">از کشوری انجام شد که اخیراً از آن به این حساب ورودی نبوده است.</p>{% endif %}
    {% if NewDeviceOnNewNetwork %}<p class="notice-text">از دستگاهی جدید، روی شبکه‌ای انجام شد که این حساب اخیراً از آن استفاده نکرده است.</p>{% endif %}
    {% if AfterFailures %}<p class="notice-text">درست پیش از آن، گذرواژه‌های نادرستی برای این حساب وارد شد.</p>{% endif %}
    {% if Dormant %}<p class="notice-text">این حساب پیش از آن مدت‌ها استفاده نشده بود.</p>{% endif %}
</div>
<div class="notice">
    <p class="notice-title">جزئیات ورود</p>
    <p class="notice-text">{% if CountryName %}کشور: <span dir="auto">{{ CountryName }}</span><br />{% endif %}{% if NetworkName %}شبکه: <span dir="auto">{{ NetworkName }}</span><br />{% endif %}نشانی IP: <span dir="auto">{{ IpAddress }}</span><br />دستگاه: <span dir="auto">{{ DeviceName }}</span><br />زمان: <span dir="auto">{{ SignedInAt }}</span></p>
</div>
<p class="message">اگر خودتان بوده‌اید، کاری لازم نیست.</p>
<p class="message">اگر نبوده‌اید، همین حالا گذرواژه‌تان را تغییر دهید؛ این کار همهٔ دستگاه‌ها را خارج می‌کند.</p>
<div class="button-container">
    <a class="button" href="{{ SecureAccountLink }}">تغییر گذرواژه</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را کپی کرده و در مرورگر خود باز کنید:</p>
<div class="link-box"><a href="{{ SecureAccountLink }}">{{ SecureAccountLink }}</a></div>
<p class="muted">کشور و شبکه از <a href="https://db-ip.com">IP Geolocation by DB-IP</a> تحت مجوز <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a> آمده‌اند.</p>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000028'
    WHERE [Id] = '42000000-0000-0000-0000-000000000028';

    PRINT 'Created unusual-sign-in template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'unusual-sign-in template already exists';
END
GO

-- ============================================================
-- Template 29: account-changed-by-admin (global, Email channel)
--
-- One template for the ten things an administrator can do to an account, worded by ChangeKind
-- (AccountChangeKinds). It says "an administrator", never which one, and never the reason of a
-- lock. The button to the person's own page is left out when they can no longer sign in. Every
-- value is isolated in its own run (dir="auto"), never forced to left-to-right.
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000029')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000029', '40000000-0000-0000-0000-000000000029', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000029', '42000000-0000-0000-0000-000000000029', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0029-000000000001', '43000000-0000-0000-0000-000000000029', N'en', N'An administrator changed your account',
N'<div class="header">
    <p class="eyebrow">Your account</p>
    <h1>{% case ChangeKind %}{% when "locked" %}Your account was locked{% when "unlocked" %}Your account was unlocked{% when "deactivated" %}Your account was deactivated{% when "activated" %}Your account is active again{% when "deleted" %}Your account was deleted{% when "updated" %}Your account details were changed{% when "role-given" %}Your account was given a role{% when "role-removed" %}A role was removed from your account{% when "permission-given" %}Your account was given a permission{% when "permission-removed" %}A permission was removed from your account{% endcase %}</h1>
</div>
<p class="message">Hello <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}An administrator of {{ Platform.Name }} locked your account. You were signed out on every device, and you cannot sign in until {% if LockedUntilUtc %}the lock ends{% else %}an administrator unlocks it{% endif %}.{% when "unlocked" %}An administrator of {{ Platform.Name }} unlocked your account. You can sign in again.{% when "deactivated" %}An administrator of {{ Platform.Name }} deactivated your account. You were signed out on every device and can no longer sign in.{% when "activated" %}An administrator of {{ Platform.Name }} activated your account. You can sign in again.{% when "deleted" %}An administrator of {{ Platform.Name }} deleted your account. You were signed out on every device and can no longer sign in.{% when "updated" %}An administrator of {{ Platform.Name }} changed the details of your account.{% when "role-given" %}An administrator of {{ Platform.Name }} gave your account a role.{% when "role-removed" %}An administrator of {{ Platform.Name }} removed a role from your account.{% when "permission-given" %}An administrator of {{ Platform.Name }} gave your account a permission.{% when "permission-removed" %}An administrator of {{ Platform.Name }} removed a permission from your account.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Details</p>
    <p class="notice-text">{% if RoleName %}Role: <span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}Permission: <span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}Application: <span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}The lock ends: <span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}Changed: name<br />{% endif %}{% if PhoneChanged %}Changed: phone number<br />{% endif %}{% if LanguageChanged %}Changed: language<br />{% endif %}{% if TimeZoneChanged %}Changed: time zone<br />{% endif %}{% if PictureChanged %}Changed: picture<br />{% endif %}When: <span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">If you expected this, there is nothing to do. If you did not, contact your administrator.</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">Open your account</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0029-000000000002', '43000000-0000-0000-0000-000000000029', N'ar', N'أجرى أحد المسؤولين تغييرًا على حسابك',
N'<div class="header">
    <p class="eyebrow">حسابك</p>
    <h1>{% case ChangeKind %}{% when "locked" %}قُفل حسابك{% when "unlocked" %}فُتح قفل حسابك{% when "deactivated" %}عُطّل حسابك{% when "activated" %}أُعيد تفعيل حسابك{% when "deleted" %}حُذف حسابك{% when "updated" %}تغيّرت بيانات حسابك{% when "role-given" %}أُعطي حسابك دورًا{% when "role-removed" %}أُزيل دور من حسابك{% when "permission-given" %}أُعطي حسابك صلاحية{% when "permission-removed" %}أُزيلت صلاحية من حسابك{% endcase %}</h1>
</div>
<p class="message">مرحبًا <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}قفل أحد مسؤولي {{ Platform.Name }} حسابك. سُجّل خروجك من كل أجهزتك، ولا يمكنك تسجيل الدخول حتى {% if LockedUntilUtc %}ينتهي القفل{% else %}يفتح أحد المسؤولين القفل{% endif %}.{% when "unlocked" %}فتح أحد مسؤولي {{ Platform.Name }} قفل حسابك. يمكنك تسجيل الدخول من جديد.{% when "deactivated" %}عطّل أحد مسؤولي {{ Platform.Name }} حسابك. سُجّل خروجك من كل أجهزتك، ولم يعد بإمكانك تسجيل الدخول.{% when "activated" %}فعّل أحد مسؤولي {{ Platform.Name }} حسابك. يمكنك تسجيل الدخول من جديد.{% when "deleted" %}حذف أحد مسؤولي {{ Platform.Name }} حسابك. سُجّل خروجك من كل أجهزتك، ولم يعد بإمكانك تسجيل الدخول.{% when "updated" %}غيّر أحد مسؤولي {{ Platform.Name }} بيانات حسابك.{% when "role-given" %}أعطى أحد مسؤولي {{ Platform.Name }} حسابك دورًا.{% when "role-removed" %}أزال أحد مسؤولي {{ Platform.Name }} دورًا من حسابك.{% when "permission-given" %}أعطى أحد مسؤولي {{ Platform.Name }} حسابك صلاحية.{% when "permission-removed" %}أزال أحد مسؤولي {{ Platform.Name }} صلاحية من حسابك.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">التفاصيل</p>
    <p class="notice-text">{% if RoleName %}الدور: <span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}الصلاحية: <span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}التطبيق: <span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}ينتهي القفل: <span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}ما تغيّر: الاسم<br />{% endif %}{% if PhoneChanged %}ما تغيّر: رقم الهاتف<br />{% endif %}{% if LanguageChanged %}ما تغيّر: اللغة<br />{% endif %}{% if TimeZoneChanged %}ما تغيّر: المنطقة الزمنية<br />{% endif %}{% if PictureChanged %}ما تغيّر: الصورة<br />{% endif %}الوقت: <span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">إن كنت تتوقّع هذا، فلا شيء عليك فعله. وإن لم تكن تتوقّعه، فتواصل مع المسؤول.</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">فتح حسابك</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0029-000000000003', '43000000-0000-0000-0000-000000000029', N'tr', N'Bir yönetici hesabınızda değişiklik yaptı',
N'<div class="header">
    <p class="eyebrow">Hesabınız</p>
    <h1>{% case ChangeKind %}{% when "locked" %}Hesabınız kilitlendi{% when "unlocked" %}Hesabınızın kilidi açıldı{% when "deactivated" %}Hesabınız devre dışı bırakıldı{% when "activated" %}Hesabınız yeniden etkin{% when "deleted" %}Hesabınız silindi{% when "updated" %}Hesap bilgileriniz değiştirildi{% when "role-given" %}Hesabınıza bir rol verildi{% when "role-removed" %}Hesabınızdan bir rol kaldırıldı{% when "permission-given" %}Hesabınıza bir izin verildi{% when "permission-removed" %}Hesabınızdan bir izin kaldırıldı{% endcase %}</h1>
</div>
<p class="message">Merhaba <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}{{ Platform.Name }} yöneticilerinden biri hesabınızı kilitledi. Tüm cihazlarda oturumunuz kapatıldı ve {% if LockedUntilUtc %}kilit bitene{% else %}bir yönetici kilidi açana{% endif %} kadar giriş yapamazsınız.{% when "unlocked" %}{{ Platform.Name }} yöneticilerinden biri hesabınızın kilidini açtı. Yeniden giriş yapabilirsiniz.{% when "deactivated" %}{{ Platform.Name }} yöneticilerinden biri hesabınızı devre dışı bıraktı. Tüm cihazlarda oturumunuz kapatıldı ve artık giriş yapamazsınız.{% when "activated" %}{{ Platform.Name }} yöneticilerinden biri hesabınızı etkinleştirdi. Yeniden giriş yapabilirsiniz.{% when "deleted" %}{{ Platform.Name }} yöneticilerinden biri hesabınızı sildi. Tüm cihazlarda oturumunuz kapatıldı ve artık giriş yapamazsınız.{% when "updated" %}{{ Platform.Name }} yöneticilerinden biri hesap bilgilerinizi değiştirdi.{% when "role-given" %}{{ Platform.Name }} yöneticilerinden biri hesabınıza bir rol verdi.{% when "role-removed" %}{{ Platform.Name }} yöneticilerinden biri hesabınızdan bir rolü kaldırdı.{% when "permission-given" %}{{ Platform.Name }} yöneticilerinden biri hesabınıza bir izin verdi.{% when "permission-removed" %}{{ Platform.Name }} yöneticilerinden biri hesabınızdan bir izni kaldırdı.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Ayrıntılar</p>
    <p class="notice-text">{% if RoleName %}Rol: <span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}İzin: <span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}Uygulama: <span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}Kilidin bitişi: <span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}Değişenler: ad<br />{% endif %}{% if PhoneChanged %}Değişenler: telefon numarası<br />{% endif %}{% if LanguageChanged %}Değişenler: dil<br />{% endif %}{% if TimeZoneChanged %}Değişenler: saat dilimi<br />{% endif %}{% if PictureChanged %}Değişenler: resim<br />{% endif %}Zaman: <span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">Bunu bekliyorduysanız yapmanız gereken bir şey yok. Beklemiyorduysanız yöneticinize başvurun.</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">Hesabınızı açın</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0029-000000000004', '43000000-0000-0000-0000-000000000029', N'fr', N'Un administrateur a modifié votre compte',
N'<div class="header">
    <p class="eyebrow">Votre compte</p>
    <h1>{% case ChangeKind %}{% when "locked" %}Votre compte a été verrouillé{% when "unlocked" %}Votre compte a été déverrouillé{% when "deactivated" %}Votre compte a été désactivé{% when "activated" %}Votre compte est de nouveau actif{% when "deleted" %}Votre compte a été supprimé{% when "updated" %}Les informations de votre compte ont été modifiées{% when "role-given" %}Un rôle a été attribué à votre compte{% when "role-removed" %}Un rôle a été retiré de votre compte{% when "permission-given" %}Une permission a été accordée à votre compte{% when "permission-removed" %}Une permission a été retirée de votre compte{% endcase %}</h1>
</div>
<p class="message">Bonjour <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}Un administrateur de {{ Platform.Name }} a verrouillé votre compte. Vous avez été déconnecté de tous vos appareils et vous ne pouvez pas vous connecter {% if LockedUntilUtc %}avant la fin du verrouillage{% else %}tant qu''un administrateur ne l''a pas déverrouillé{% endif %}.{% when "unlocked" %}Un administrateur de {{ Platform.Name }} a déverrouillé votre compte. Vous pouvez vous connecter de nouveau.{% when "deactivated" %}Un administrateur de {{ Platform.Name }} a désactivé votre compte. Vous avez été déconnecté de tous vos appareils et vous ne pouvez plus vous connecter.{% when "activated" %}Un administrateur de {{ Platform.Name }} a activé votre compte. Vous pouvez vous connecter de nouveau.{% when "deleted" %}Un administrateur de {{ Platform.Name }} a supprimé votre compte. Vous avez été déconnecté de tous vos appareils et vous ne pouvez plus vous connecter.{% when "updated" %}Un administrateur de {{ Platform.Name }} a modifié les informations de votre compte.{% when "role-given" %}Un administrateur de {{ Platform.Name }} a attribué un rôle à votre compte.{% when "role-removed" %}Un administrateur de {{ Platform.Name }} a retiré un rôle de votre compte.{% when "permission-given" %}Un administrateur de {{ Platform.Name }} a accordé une permission à votre compte.{% when "permission-removed" %}Un administrateur de {{ Platform.Name }} a retiré une permission de votre compte.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">Détails</p>
    <p class="notice-text">{% if RoleName %}Rôle : <span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}Permission : <span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}Application : <span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}Fin du verrouillage : <span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}Modifié : nom<br />{% endif %}{% if PhoneChanged %}Modifié : numéro de téléphone<br />{% endif %}{% if LanguageChanged %}Modifié : langue<br />{% endif %}{% if TimeZoneChanged %}Modifié : fuseau horaire<br />{% endif %}{% if PictureChanged %}Modifié : photo<br />{% endif %}Quand : <span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">Si vous vous y attendiez, vous n''avez rien à faire. Sinon, contactez votre administrateur.</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">Ouvrir votre compte</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0029-000000000005', '43000000-0000-0000-0000-000000000029', N'zh', N'管理员更改了您的账户',
N'<div class="header">
    <p class="eyebrow">您的账户</p>
    <h1>{% case ChangeKind %}{% when "locked" %}您的账户已被锁定{% when "unlocked" %}您的账户已解锁{% when "deactivated" %}您的账户已被停用{% when "activated" %}您的账户已重新启用{% when "deleted" %}您的账户已被删除{% when "updated" %}您的账户资料已被更改{% when "role-given" %}您的账户获得了一个角色{% when "role-removed" %}您的账户被移除了一个角色{% when "permission-given" %}您的账户获得了一项权限{% when "permission-removed" %}您的账户被移除了一项权限{% endcase %}</h1>
</div>
<p class="message">您好 <span dir="auto">{{ UserName }}</span>，</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}{{ Platform.Name }} 的管理员锁定了您的账户。您已在所有设备上退出登录，{% if LockedUntilUtc %}在锁定结束之前{% else %}在管理员解锁之前{% endif %}无法登录。{% when "unlocked" %}{{ Platform.Name }} 的管理员解锁了您的账户。您可以重新登录。{% when "deactivated" %}{{ Platform.Name }} 的管理员停用了您的账户。您已在所有设备上退出登录，并且无法再登录。{% when "activated" %}{{ Platform.Name }} 的管理员启用了您的账户。您可以重新登录。{% when "deleted" %}{{ Platform.Name }} 的管理员删除了您的账户。您已在所有设备上退出登录，并且无法再登录。{% when "updated" %}{{ Platform.Name }} 的管理员更改了您的账户资料。{% when "role-given" %}{{ Platform.Name }} 的管理员为您的账户分配了一个角色。{% when "role-removed" %}{{ Platform.Name }} 的管理员移除了您账户的一个角色。{% when "permission-given" %}{{ Platform.Name }} 的管理员为您的账户授予了一项权限。{% when "permission-removed" %}{{ Platform.Name }} 的管理员移除了您账户的一项权限。{% endcase %}</p>
<div class="notice">
    <p class="notice-title">详情</p>
    <p class="notice-text">{% if RoleName %}角色：<span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}权限：<span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}应用：<span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}锁定结束时间：<span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}已更改：姓名<br />{% endif %}{% if PhoneChanged %}已更改：电话号码<br />{% endif %}{% if LanguageChanged %}已更改：语言<br />{% endif %}{% if TimeZoneChanged %}已更改：时区<br />{% endif %}{% if PictureChanged %}已更改：头像<br />{% endif %}时间：<span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">如果这在您的预料之中，则无需任何操作。如果不是，请联系您的管理员。</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">打开您的账户</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器中：</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0029-000000000006', '43000000-0000-0000-0000-000000000029', N'ur', N'ایک منتظم نے آپ کے اکاؤنٹ میں تبدیلی کی',
N'<div class="header">
    <p class="eyebrow">آپ کا اکاؤنٹ</p>
    <h1>{% case ChangeKind %}{% when "locked" %}آپ کا اکاؤنٹ مقفل کر دیا گیا{% when "unlocked" %}آپ کے اکاؤنٹ کا قفل کھول دیا گیا{% when "deactivated" %}آپ کا اکاؤنٹ غیر فعال کر دیا گیا{% when "activated" %}آپ کا اکاؤنٹ دوبارہ فعال ہے{% when "deleted" %}آپ کا اکاؤنٹ حذف کر دیا گیا{% when "updated" %}آپ کے اکاؤنٹ کی معلومات تبدیل کر دی گئیں{% when "role-given" %}آپ کے اکاؤنٹ کو ایک کردار دیا گیا{% when "role-removed" %}آپ کے اکاؤنٹ سے ایک کردار ہٹا دیا گیا{% when "permission-given" %}آپ کے اکاؤنٹ کو ایک اجازت دی گئی{% when "permission-removed" %}آپ کے اکاؤنٹ سے ایک اجازت ہٹا دی گئی{% endcase %}</h1>
</div>
<p class="message">السلام علیکم <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}{{ Platform.Name }} کے ایک منتظم نے آپ کا اکاؤنٹ مقفل کر دیا۔ آپ کو تمام آلات سے سائن آؤٹ کر دیا گیا ہے، اور {% if LockedUntilUtc %}قفل ختم ہونے{% else %}کسی منتظم کے قفل کھولنے{% endif %} تک آپ سائن ان نہیں کر سکتے۔{% when "unlocked" %}{{ Platform.Name }} کے ایک منتظم نے آپ کے اکاؤنٹ کا قفل کھول دیا۔ آپ دوبارہ سائن ان کر سکتے ہیں۔{% when "deactivated" %}{{ Platform.Name }} کے ایک منتظم نے آپ کا اکاؤنٹ غیر فعال کر دیا۔ آپ کو تمام آلات سے سائن آؤٹ کر دیا گیا ہے، اور آپ اب سائن ان نہیں کر سکتے۔{% when "activated" %}{{ Platform.Name }} کے ایک منتظم نے آپ کا اکاؤنٹ فعال کر دیا۔ آپ دوبارہ سائن ان کر سکتے ہیں۔{% when "deleted" %}{{ Platform.Name }} کے ایک منتظم نے آپ کا اکاؤنٹ حذف کر دیا۔ آپ کو تمام آلات سے سائن آؤٹ کر دیا گیا ہے، اور آپ اب سائن ان نہیں کر سکتے۔{% when "updated" %}{{ Platform.Name }} کے ایک منتظم نے آپ کے اکاؤنٹ کی معلومات تبدیل کیں۔{% when "role-given" %}{{ Platform.Name }} کے ایک منتظم نے آپ کے اکاؤنٹ کو ایک کردار دیا۔{% when "role-removed" %}{{ Platform.Name }} کے ایک منتظم نے آپ کے اکاؤنٹ سے ایک کردار ہٹا دیا۔{% when "permission-given" %}{{ Platform.Name }} کے ایک منتظم نے آپ کے اکاؤنٹ کو ایک اجازت دی۔{% when "permission-removed" %}{{ Platform.Name }} کے ایک منتظم نے آپ کے اکاؤنٹ سے ایک اجازت ہٹا دی۔{% endcase %}</p>
<div class="notice">
    <p class="notice-title">تفصیلات</p>
    <p class="notice-text">{% if RoleName %}کردار: <span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}اجازت: <span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}ایپلیکیشن: <span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}قفل ختم ہونے کا وقت: <span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}کیا تبدیل ہوا: نام<br />{% endif %}{% if PhoneChanged %}کیا تبدیل ہوا: فون نمبر<br />{% endif %}{% if LanguageChanged %}کیا تبدیل ہوا: زبان<br />{% endif %}{% if TimeZoneChanged %}کیا تبدیل ہوا: ٹائم زون<br />{% endif %}{% if PictureChanged %}کیا تبدیل ہوا: تصویر<br />{% endif %}وقت: <span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">اگر آپ کو اس کی توقع تھی تو کچھ کرنے کی ضرورت نہیں۔ اگر نہیں تھی تو اپنے منتظم سے رابطہ کریں۔</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">اپنا اکاؤنٹ کھولیں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}'),
    ('44000000-0000-0000-0029-000000000007', '43000000-0000-0000-0000-000000000029', N'fa', N'یکی از مدیران تغییری در حساب شما داد',
N'<div class="header">
    <p class="eyebrow">حساب شما</p>
    <h1>{% case ChangeKind %}{% when "locked" %}حساب شما قفل شد{% when "unlocked" %}قفل حساب شما باز شد{% when "deactivated" %}حساب شما غیرفعال شد{% when "activated" %}حساب شما دوباره فعال است{% when "deleted" %}حساب شما حذف شد{% when "updated" %}اطلاعات حساب شما تغییر کرد{% when "role-given" %}نقشی به حساب شما داده شد{% when "role-removed" %}نقشی از حساب شما برداشته شد{% when "permission-given" %}مجوزی به حساب شما داده شد{% when "permission-removed" %}مجوزی از حساب شما برداشته شد{% endcase %}</h1>
</div>
<p class="message">سلام <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">{% case ChangeKind %}{% when "locked" %}یکی از مدیران {{ Platform.Name }} حساب شما را قفل کرد. از همه دستگاه‌ها خارج شده‌اید و تا {% if LockedUntilUtc %}پایان قفل{% else %}زمانی که یکی از مدیران قفل را باز کند{% endif %} نمی‌توانید وارد شوید.{% when "unlocked" %}یکی از مدیران {{ Platform.Name }} قفل حساب شما را باز کرد. می‌توانید دوباره وارد شوید.{% when "deactivated" %}یکی از مدیران {{ Platform.Name }} حساب شما را غیرفعال کرد. از همه دستگاه‌ها خارج شده‌اید و دیگر نمی‌توانید وارد شوید.{% when "activated" %}یکی از مدیران {{ Platform.Name }} حساب شما را فعال کرد. می‌توانید دوباره وارد شوید.{% when "deleted" %}یکی از مدیران {{ Platform.Name }} حساب شما را حذف کرد. از همه دستگاه‌ها خارج شده‌اید و دیگر نمی‌توانید وارد شوید.{% when "updated" %}یکی از مدیران {{ Platform.Name }} اطلاعات حساب شما را تغییر داد.{% when "role-given" %}یکی از مدیران {{ Platform.Name }} نقشی به حساب شما داد.{% when "role-removed" %}یکی از مدیران {{ Platform.Name }} نقشی را از حساب شما برداشت.{% when "permission-given" %}یکی از مدیران {{ Platform.Name }} مجوزی به حساب شما داد.{% when "permission-removed" %}یکی از مدیران {{ Platform.Name }} مجوزی را از حساب شما برداشت.{% endcase %}</p>
<div class="notice">
    <p class="notice-title">جزئیات</p>
    <p class="notice-text">{% if RoleName %}نقش: <span dir="auto">{{ RoleName }}</span><br />{% endif %}{% if PermissionName %}مجوز: <span dir="auto">{{ PermissionName }}</span><br />{% endif %}{% if ApplicationName %}برنامه: <span dir="auto">{{ ApplicationName }}</span><br />{% endif %}{% if LockedUntilUtc %}پایان قفل: <span dir="auto">{{ LockedUntilUtc }}</span><br />{% endif %}{% if NameChanged %}چه چیزی تغییر کرد: نام<br />{% endif %}{% if PhoneChanged %}چه چیزی تغییر کرد: شماره تلفن<br />{% endif %}{% if LanguageChanged %}چه چیزی تغییر کرد: زبان<br />{% endif %}{% if TimeZoneChanged %}چه چیزی تغییر کرد: منطقه زمانی<br />{% endif %}{% if PictureChanged %}چه چیزی تغییر کرد: تصویر<br />{% endif %}زمان: <span dir="auto">{{ OccurredAtUtc }}</span></p>
</div>
<p class="message">اگر انتظار این را داشتید، لازم نیست کاری انجام دهید. در غیر این صورت با مدیر خود تماس بگیرید.</p>
{% if AccountLink %}<div class="button-container">
    <a class="button" href="{{ AccountLink }}">باز کردن حساب شما</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود رونوشت کنید:</p>
<div class="link-box"><a href="{{ AccountLink }}">{{ AccountLink }}</a></div>{% endif %}');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000029'
    WHERE [Id] = '42000000-0000-0000-0000-000000000029';

    PRINT 'Created account-changed-by-admin template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-changed-by-admin template already exists';
END
GO

-- ============================================================
-- Template 30: account-created-by-admin (global, Email channel)
--
-- The welcome message of an account an administrator added without a password. The button opens the
-- sign-in page and nothing else: no token, no code. The security page is a plain link in the text, so
-- the one button is the next step. The name is isolated in its own run (dir="auto").
-- ============================================================
DECLARE @SystemUserId UNIQUEIDENTIFIER = '00000000-0000-0000-0000-000000000001';

IF NOT EXISTS (SELECT 1 FROM [dbo].[NotificationTemplates] WHERE [Id] = '42000000-0000-0000-0000-000000000030')
BEGIN
    INSERT INTO [dbo].[NotificationTemplates] ([Id], [NotificationTypeId], [ApplicationId], [Channel], [DefaultLanguage], [CreatedAt], [CreatedBy])
    VALUES ('42000000-0000-0000-0000-000000000030', '40000000-0000-0000-0000-000000000030', NULL, 1, N'en', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateVersions] ([Id], [TemplateId], [VersionNumber], [ChangeNote], [CreatedAt], [CreatedBy])
    VALUES ('43000000-0000-0000-0000-000000000030', '42000000-0000-0000-0000-000000000030', 1, N'Initial version (default design)', GETUTCDATE(), @SystemUserId);

    INSERT INTO [dbo].[NotificationTemplateTranslations] ([Id], [VersionId], [LanguageCode], [Subject], [BodyHtml])
    VALUES
    ('44000000-0000-0000-0030-000000000001', '43000000-0000-0000-0000-000000000030', N'en', N'Your account is ready',
N'<div class="header">
    <p class="eyebrow">Your account</p>
    <h1>Your account on {{ Platform.Name }} is ready</h1>
</div>
<p class="message">Hello <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">We created an account for you with this address, and it is ready now. Open the sign-in page, type your address, then choose to sign in with a code sent to it.</p>
<p class="message">You do not need a password. You can add one later from the <a href="{{ ManageSecurityLink }}">security page</a>.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Sign in</a>
</div>
<p class="link-fallback">If the button does not work, copy this link into your browser:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">If you did not expect this message, you can ignore it: nobody can sign in to this account without the code sent to this address.</p>'),
    ('44000000-0000-0000-0030-000000000002', '43000000-0000-0000-0000-000000000030', N'ar', N'حسابك جاهز',
N'<div class="header">
    <p class="eyebrow">حسابك</p>
    <h1>حسابك على {{ Platform.Name }} جاهز</h1>
</div>
<p class="message">مرحبًا <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">أنشأنا لك حسابًا بهذا البريد، وهو جاهز الآن. افتح صفحة الدخول، واكتب بريدك، ثم اختر الدخول برمز يصلك على البريد.</p>
<p class="message">لا تحتاج إلى كلمة مرور، ويمكنك إضافة واحدة لاحقًا من <a href="{{ ManageSecurityLink }}">صفحة الأمان</a>.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">تسجيل الدخول</a>
</div>
<p class="link-fallback">إن لم يعمل الزر، فانسخ هذا الرابط والصقه في متصفحك:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">إن لم تكن تتوقّع هذه الرسالة، فيمكنك تجاهلها: لا يستطيع أحد الدخول إلى هذا الحساب بلا الرمز الذي يصل إلى هذا البريد.</p>'),
    ('44000000-0000-0000-0030-000000000003', '43000000-0000-0000-0000-000000000030', N'tr', N'Hesabınız hazır',
N'<div class="header">
    <p class="eyebrow">Hesabınız</p>
    <h1>{{ Platform.Name }} hesabınız hazır</h1>
</div>
<p class="message">Merhaba <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">Bu adresle sizin için bir hesap oluşturduk ve hesabınız artık hazır. Giriş sayfasını açın, adresinizi yazın, ardından bu adrese gönderilen bir kodla giriş yapmayı seçin.</p>
<p class="message">Parolaya ihtiyacınız yok. İsterseniz daha sonra <a href="{{ ManageSecurityLink }}">güvenlik sayfasından</a> bir parola ekleyebilirsiniz.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Giriş yap</a>
</div>
<p class="link-fallback">Düğme çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">Bu mesajı beklemiyorduysanız yok sayabilirsiniz: bu adrese gönderilen kod olmadan kimse bu hesaba giriş yapamaz.</p>'),
    ('44000000-0000-0000-0030-000000000004', '43000000-0000-0000-0000-000000000030', N'fr', N'Votre compte est prêt',
N'<div class="header">
    <p class="eyebrow">Votre compte</p>
    <h1>Votre compte {{ Platform.Name }} est prêt</h1>
</div>
<p class="message">Bonjour <span dir="auto">{{ UserName }}</span>,</p>
<p class="message">Nous vous avons créé un compte avec cette adresse, et il est prêt. Ouvrez la page de connexion, saisissez votre adresse, puis choisissez de vous connecter avec un code envoyé à cette adresse.</p>
<p class="message">Vous n’avez pas besoin de mot de passe. Vous pourrez en ajouter un plus tard depuis la <a href="{{ ManageSecurityLink }}">page Sécurité</a>.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">Se connecter</a>
</div>
<p class="link-fallback">Si le bouton ne fonctionne pas, copiez ce lien dans votre navigateur :</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">Si vous n’attendiez pas ce message, vous pouvez l’ignorer : personne ne peut se connecter à ce compte sans le code envoyé à cette adresse.</p>'),
    ('44000000-0000-0000-0030-000000000005', '43000000-0000-0000-0000-000000000030', N'zh', N'您的账户已就绪',
N'<div class="header">
    <p class="eyebrow">您的账户</p>
    <h1>您的 {{ Platform.Name }} 账户已就绪</h1>
</div>
<p class="message"><span dir="auto">{{ UserName }}</span>，您好：</p>
<p class="message">我们已使用此邮箱为您创建了账户，现在即可使用。打开登录页面，输入您的邮箱，然后选择使用发送到该邮箱的验证码登录。</p>
<p class="message">您不需要密码。以后可以在<a href="{{ ManageSecurityLink }}">安全页面</a>添加密码。</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">登录</a>
</div>
<p class="link-fallback">如果按钮无法使用，请将此链接复制到浏览器中：</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">如果您没有预料到这封邮件，可以忽略它：没有发送到此邮箱的验证码，任何人都无法登录此账户。</p>'),
    ('44000000-0000-0000-0030-000000000006', '43000000-0000-0000-0000-000000000030', N'ur', N'آپ کا اکاؤنٹ تیار ہے',
N'<div class="header">
    <p class="eyebrow">آپ کا اکاؤنٹ</p>
    <h1>{{ Platform.Name }} پر آپ کا اکاؤنٹ تیار ہے</h1>
</div>
<p class="message">السلام علیکم <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">ہم نے اس پتے سے آپ کے لیے ایک اکاؤنٹ بنایا ہے، اور وہ اب تیار ہے۔ سائن اِن کا صفحہ کھولیں، اپنا پتہ لکھیں، پھر اس پتے پر بھیجے گئے کوڈ سے سائن اِن کا انتخاب کریں۔</p>
<p class="message">آپ کو پاس ورڈ کی ضرورت نہیں۔ آپ بعد میں <a href="{{ ManageSecurityLink }}">سیکیورٹی کے صفحے</a> سے پاس ورڈ شامل کر سکتے ہیں۔</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">سائن اِن کریں</a>
</div>
<p class="link-fallback">اگر بٹن کام نہ کرے تو یہ لنک اپنے براؤزر میں کاپی کریں:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">اگر آپ کو اس پیغام کی توقع نہیں تھی تو اسے نظر انداز کر سکتے ہیں: اس پتے پر بھیجے گئے کوڈ کے بغیر کوئی اس اکاؤنٹ میں سائن اِن نہیں کر سکتا۔</p>'),
    ('44000000-0000-0000-0030-000000000007', '43000000-0000-0000-0000-000000000030', N'fa', N'حساب شما آماده است',
N'<div class="header">
    <p class="eyebrow">حساب شما</p>
    <h1>حساب شما در {{ Platform.Name }} آماده است</h1>
</div>
<p class="message">سلام <span dir="auto">{{ UserName }}</span>،</p>
<p class="message">با این نشانی برای شما حسابی ساختیم و اکنون آماده است. صفحهٔ ورود را باز کنید، نشانی خود را بنویسید، سپس ورود با کدی را که به این نشانی فرستاده می‌شود انتخاب کنید.</p>
<p class="message">به گذرواژه نیاز ندارید. بعدها می‌توانید از <a href="{{ ManageSecurityLink }}">صفحهٔ امنیت</a> گذرواژه‌ای اضافه کنید.</p>
<div class="button-container">
    <a class="button" href="{{ SignInLink }}">ورود</a>
</div>
<p class="link-fallback">اگر دکمه کار نکرد، این پیوند را در مرورگر خود رونوشت کنید:</p>
<div class="link-box"><a href="{{ SignInLink }}">{{ SignInLink }}</a></div>
<p class="message">اگر انتظار این پیام را نداشتید، می‌توانید آن را نادیده بگیرید: هیچ‌کس بدون کدی که به این نشانی فرستاده می‌شود نمی‌تواند وارد این حساب شود.</p>');

    UPDATE [dbo].[NotificationTemplates]
    SET [PublishedVersionId] = '43000000-0000-0000-0000-000000000030'
    WHERE [Id] = '42000000-0000-0000-0000-000000000030';

    PRINT 'Created account-created-by-admin template (v1 published, 7 translations)';
END
ELSE
BEGIN
    PRINT 'account-created-by-admin template already exists';
END
GO
