package core

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"net/url"
	"strings"
	"sync"
	"time"

	"github.com/minio/minio-go/v7"
	"github.com/minio/minio-go/v7/pkg/credentials"
)

// Storage keeps the files (images) by key
type Storage interface {
	Put(ctx context.Context, key string, data []byte, contentType, cacheControl string) error
	Delete(ctx context.Context, key string) error
	// DeletePrefix removes every object under the prefix; answers how many
	DeletePrefix(ctx context.Context, prefix string) (int, error)
	PresignedGet(ctx context.Context, key string, ttl time.Duration) string
	// PublicURL is set when S3_PUBLIC_BASE_URL is
	PublicURL(key string) (string, bool)
	Read(ctx context.Context, key string) ([]byte, bool, error)
	// Ping says whether the bucket answers (the storage check of /health)
	Ping(ctx context.Context) error
	// List calls fn with every object under the prefix and when it was last written (the
	// cleanup of orphans, 02 §9.5); an error of fn stops it
	List(ctx context.Context, prefix string, fn func(key string, modified time.Time) error) error
}

// MemoryStorage is for tests (STORAGE_BACKEND=memory); URLs point nowhere
type MemoryStorage struct {
	mu      sync.Mutex
	Objects map[string][]byte
	// When each object was written (a test ages one by changing it); missing is the zero time
	Modified map[string]time.Time
}

func NewMemoryStorage() *MemoryStorage {
	return &MemoryStorage{Objects: map[string][]byte{}, Modified: map[string]time.Time{}}
}

func (m *MemoryStorage) Put(_ context.Context, key string, data []byte, _, _ string) error {
	m.mu.Lock()
	m.Objects[key] = data
	if m.Modified == nil {
		m.Modified = map[string]time.Time{}
	}
	m.Modified[key] = time.Now()
	m.mu.Unlock()
	return nil
}

// SetModified ages an object, for the tests of the cleanup
func (m *MemoryStorage) SetModified(key string, at time.Time) {
	m.mu.Lock()
	if m.Modified == nil {
		m.Modified = map[string]time.Time{}
	}
	m.Modified[key] = at
	m.mu.Unlock()
}

func (m *MemoryStorage) List(_ context.Context, prefix string, fn func(key string, modified time.Time) error) error {
	m.mu.Lock()
	type object struct {
		key      string
		modified time.Time
	}
	var objects []object
	for key := range m.Objects {
		if strings.HasPrefix(key, prefix) {
			objects = append(objects, object{key, m.Modified[key]})
		}
	}
	m.mu.Unlock()
	for _, o := range objects {
		if err := fn(o.key, o.modified); err != nil {
			return err
		}
	}
	return nil
}

func (m *MemoryStorage) Delete(_ context.Context, key string) error {
	m.mu.Lock()
	delete(m.Objects, key)
	delete(m.Modified, key)
	m.mu.Unlock()
	return nil
}

func (m *MemoryStorage) DeletePrefix(_ context.Context, prefix string) (int, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	n := 0
	for key := range m.Objects {
		if strings.HasPrefix(key, prefix) {
			delete(m.Objects, key)
			n++
		}
	}
	return n, nil
}

func (m *MemoryStorage) PresignedGet(_ context.Context, key string, ttl time.Duration) string {
	return fmt.Sprintf("memory://%s?ttl=%d", key, int64(ttl.Seconds()))
}

func (m *MemoryStorage) PublicURL(string) (string, bool) { return "", false }

func (m *MemoryStorage) Ping(context.Context) error { return nil }

func (m *MemoryStorage) Read(_ context.Context, key string) ([]byte, bool, error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	data, ok := m.Objects[key]
	return data, ok, nil
}

// S3Storage is any S3 compatible service (RustFS, MinIO, Cloudflare R2, AWS S3)
type S3Storage struct {
	client     *minio.Client
	bucket     string
	publicBase string
}

func NewS3Storage(s *Settings) (*S3Storage, error) {
	endpoint, err := url.Parse(s.S3Endpoint)
	if err != nil || endpoint.Host == "" {
		return nil, fmt.Errorf("S3_ENDPOINT: %q is not a URL", s.S3Endpoint)
	}
	lookup := minio.BucketLookupDNS
	if s.S3ForcePathStyle {
		lookup = minio.BucketLookupPath
	}
	var creds *credentials.Credentials
	if s.S3AccessKeyID != "" && s.S3SecretAccessKey != "" {
		creds = credentials.NewStaticV4(s.S3AccessKeyID, s.S3SecretAccessKey, "")
	} else {
		creds = credentials.NewStatic("", "", "", credentials.SignatureAnonymous)
	}
	client, err := minio.New(endpoint.Host, &minio.Options{Creds: creds, Secure: endpoint.Scheme == "https",
		Region: s.S3Region, BucketLookup: lookup})
	if err != nil {
		return nil, fmt.Errorf("S3: %w", err)
	}
	return &S3Storage{client: client, bucket: s.S3Bucket, publicBase: s.S3PublicBaseURL}, nil
}

// Put writes the object. A private one (cache control "private…": the PDFs, XMLs and the
// files of the support) is sent as a download, never shown by the browser in the API's
// or the bucket's origin (API-18)
func (s *S3Storage) Put(ctx context.Context, key string, data []byte, contentType, cacheControl string) error {
	options := minio.PutObjectOptions{ContentType: contentType, CacheControl: cacheControl}
	if strings.HasPrefix(cacheControl, "private") {
		options.ContentDisposition = "attachment"
	}
	_, err := s.client.PutObject(ctx, s.bucket, key, bytes.NewReader(data), int64(len(data)), options)
	if err != nil {
		return fmt.Errorf("S3 put %s: %w", key, err)
	}
	return nil
}

func (s *S3Storage) Delete(ctx context.Context, key string) error {
	if err := s.client.RemoveObject(ctx, s.bucket, key, minio.RemoveObjectOptions{}); err != nil {
		return fmt.Errorf("S3 delete %s: %w", key, err)
	}
	return nil
}

func (s *S3Storage) DeletePrefix(ctx context.Context, prefix string) (int, error) {
	n := 0
	for object := range s.client.ListObjects(ctx, s.bucket, minio.ListObjectsOptions{Prefix: prefix, Recursive: true}) {
		if object.Err != nil {
			return n, fmt.Errorf("S3 list %s: %w", prefix, object.Err)
		}
		if err := s.Delete(ctx, object.Key); err != nil {
			return n, err
		}
		n++
	}
	return n, nil
}

func (s *S3Storage) List(ctx context.Context, prefix string, fn func(key string, modified time.Time) error) error {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	for object := range s.client.ListObjects(ctx, s.bucket, minio.ListObjectsOptions{Prefix: prefix, Recursive: true}) {
		if object.Err != nil {
			return fmt.Errorf("S3 list %s: %w", prefix, object.Err)
		}
		if err := fn(object.Key, object.LastModified); err != nil {
			return err
		}
	}
	return nil
}

// PresignedGet links a private file as a download (response-content-disposition): an
// <img> still shows it, but opening the link never renders an uploaded PDF or HTML in the
// browser (API-18)
func (s *S3Storage) PresignedGet(ctx context.Context, key string, ttl time.Duration) string {
	params := url.Values{}
	params.Set("response-content-disposition", "attachment")
	u, err := s.client.PresignedGetObject(ctx, s.bucket, key, ttl, params)
	if err != nil {
		return ""
	}
	return u.String()
}

func (s *S3Storage) PublicURL(key string) (string, bool) {
	if s.publicBase == "" {
		return "", false
	}
	return s.publicBase + "/" + key, true
}

func (s *S3Storage) Ping(ctx context.Context) error {
	exists, err := s.client.BucketExists(ctx, s.bucket)
	if err != nil {
		return fmt.Errorf("S3 bucket %s: %w", s.bucket, err)
	}
	if !exists {
		return fmt.Errorf("S3 bucket %s does not exist", s.bucket)
	}
	return nil
}

func (s *S3Storage) Read(ctx context.Context, key string) ([]byte, bool, error) {
	object, err := s.client.GetObject(ctx, s.bucket, key, minio.GetObjectOptions{})
	if err != nil {
		return nil, false, err
	}
	defer object.Close()
	data, err := io.ReadAll(object)
	if err != nil {
		if minio.ToErrorResponse(err).StatusCode == 404 {
			return nil, false, nil
		}
		return nil, false, err
	}
	return data, true, nil
}
