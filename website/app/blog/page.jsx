import FeatureBlog from '@/components/blogs/FeatureBlog'
import RecentNews from '@/components/blogs/RecentNews'
import FooterV2 from '@/components/footer/FooterV2'
import SecondaryNavbar from '@/components/navbar/SecondaryNavbar'
import PageHero from '@/components/shared/PageHero'
import getMarkDownData from '@/utils/getMarkDownData'

export const metadata = {
  title: 'Blog',
}

const Blog = () => {
  const blogs = getMarkDownData('content/blogs')
  return (
    <>
      <SecondaryNavbar />
      <main>
        <PageHero subtitle="BLOG GRID" title="Recent blogs created <br/> by aplio" />
        <FeatureBlog featureBlog={blogs} />
        <RecentNews blogItemData={blogs} />
      </main>
      <FooterV2 />
    </>
  )
}

export default Blog
