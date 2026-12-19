/**
 * The certificate A1 of the company on the phone (13 §4.6, 11 §14.6), for the NFC-e in contingência
 * off-line: the .pfx opened with node-forge (pure JavaScript, Hermes has no Web Crypto), checked for
 * the company (a private key RSA, within its validity, of the CNPJ root) and kept as PEM in the local
 * database, which is SQLCipher with its key in the SecureStore (db/expo.ts). It signs the QR code of
 * version 3 (RSA-SHA1, PKCS#1 v1.5), as the desktop's NfceContingency.Sign.
 */
import forge from 'node-forge';

export interface CertificateInfo {
  /** The common name (the company and its CNPJ) */
  subject: string;
  cnpj: string;
  /** ISO 8601 */
  validFrom: string;
  validUntil: string;
}

/** The certificate opened: the private key in PEM and what the settings show */
export interface OpenedCertificate {
  key: string;
  der?: string;
  info: CertificateInfo;
}

export class CertificateError extends Error {}

const CNPJ_OF_SUBJECT = /:([0-9A-Z]{14})\b/;

/** The document without its mask, letters in capitals (the CNPJ may be alphanumeric) */
export const normalDocument = (document: string) => document.toUpperCase().replace(/[^0-9A-Z]/g, '');

const day = (at: Date) => at.toLocaleDateString('pt-BR', {timeZone: 'UTC'});

/**
 * Opens a .pfx (base64) with its password and checks it for the company: the reason in a
 * CertificateError when refused.
 */
export function openCertificate(pfxBase64: string, password: string, companyCnpj: string, now: Date): OpenedCertificate {
  let p12: forge.pkcs12.Pkcs12Pfx;
  try {
    p12 = forge.pkcs12.pkcs12FromAsn1(forge.asn1.fromDer(forge.util.decode64(pfxBase64)), false, password);
  } catch {
    throw new CertificateError('Não foi possível abrir o certificado: confira o arquivo e a senha.');
  }
  const bags = (type: string) => p12.getBags({bagType: type})[type] ?? [];
  const keyBag = [...bags(forge.pki.oids.pkcs8ShroudedKeyBag), ...bags(forge.pki.oids.keyBag)].find((bag) => bag.key);
  const key = keyBag?.key as forge.pki.rsa.PrivateKey | undefined;
  if (!key || !key.n) throw new CertificateError('O arquivo não tem a chave privada RSA do certificado.');
  // The certificate of the key (the chain may come with it)
  const certificate = bags(forge.pki.oids.certBag)
    .map((bag) => bag.cert)
    .find((cert): cert is forge.pki.Certificate => !!cert && (cert.publicKey as forge.pki.rsa.PublicKey).n?.equals(key.n));
  if (!certificate) throw new CertificateError('O arquivo não tem o certificado da chave privada.');
  const {notBefore, notAfter} = certificate.validity;
  if (notBefore > now || notAfter < now) {
    throw new CertificateError(`O certificado vale de ${day(notBefore)} a ${day(notAfter)}.`);
  }
  const subject = String(certificate.subject.getField('CN')?.value ?? '');
  const cnpj = holder(certificate) ?? CNPJ_OF_SUBJECT.exec(subject)?.[1] ?? '';
  const company = normalDocument(companyCnpj);
  // The root (8 characters): the certificate of the head office serves a branch
  if (!cnpj || company.length < 8 || cnpj.slice(0, 8) !== company.slice(0, 8)) {
    throw new CertificateError('O certificado não é do CNPJ da empresa.');
  }
  return {
    key: forge.pki.privateKeyToPem(key),
    der: forge.util.encode64(forge.asn1.toDer(forge.pki.certificateToAsn1(certificate)).getBytes()),
    info: {subject, cnpj, validFrom: notBefore.toISOString(), validUntil: notAfter.toISOString()},
  };
}

/** The signature RSA-SHA1 (PKCS#1 v1.5) of the text with the private key (PEM), in base64 */
export function signer(keyPem: string): (text: string) => string {
  const key = forge.pki.privateKeyFromPem(keyPem);
  return (text) => {
    const md = forge.md.sha1.create();
    md.update(text, 'utf8');
    return forge.util.encode64(key.sign(md));
  };
}

// ICP-Brasil SAN otherName, matching FiscalCertificate.Holder in the C# issuer.
function holder(cert: forge.pki.Certificate): string | undefined {
  const san = cert.getExtension('subjectAltName') as {value: string} | undefined;
  if (!san) return;
  const entries = forge.asn1.fromDer(san.value).value;
  if (!Array.isArray(entries)) return;
  let found: string | undefined;
  for (const entry of entries) {
    if (entry.type !== 0 || entry.tagClass !== forge.asn1.Class.CONTEXT_SPECIFIC || !Array.isArray(entry.value)) continue;
    const [oid, wrapper] = entry.value;
    if (typeof oid?.value !== 'string' || forge.asn1.derToOid(oid.value) !== '2.16.76.1.3.3') continue;
    const value = Array.isArray(wrapper?.value) ? wrapper.value[0]?.value : null;
    if (found || typeof value !== 'string' || !/^[0-9A-Z]{14}$/.test(value)) throw new CertificateError('CNPJ inválido no A1.');
    found = value;
  }
  return found;
}

export function checkTerminalCertificate(opened: OpenedCertificate, cnpj: string, fingerprint: string, now: Date) {
  if (!opened?.der) throw new CertificateError('Importe novamente o A1 para assinar o XML.');
  const bytes = forge.util.decode64(opened.der);
  const cert = forge.pki.certificateFromAsn1(forge.asn1.fromDer(bytes));
  const key = forge.pki.privateKeyFromPem(opened.key);
  if (holder(cert) !== cnpj || forge.md.sha256.create().update(bytes).digest().toHex().toUpperCase() !== fingerprint ||
      cert.validity.notBefore > now || cert.validity.notAfter <= now ||
      !(cert.publicKey as forge.pki.rsa.PublicKey).n.equals(key.n)) {
    throw new CertificateError('Confira o A1, o CNPJ e a validade do certificado deste terminal.');
  }
  return opened.der;
}
