import ContactInfo from '@/components/contact/ContactInfo'
import FooterV2 from '@/components/footer/FooterV2'
import SecondaryNavbar from '@/components/navbar/SecondaryNavbar'
import ContactForm from '@/components/shared/ContactForm'
import NewsLetter from '@/components/shared/NewsLetter'
import PageHero from '@/components/shared/PageHero'

export const metadata = {
  title: 'Contato',
}

const page = () => {
  return (
    <>
      <SecondaryNavbar />
      <main>
        <PageHero
          subtitle="GET IN TOUCH"
          title="Contact our help desk <br/> for assistance"
          paragraph="Until recently, the prevailing view assumed lorem ipsum was born as a nonsense text. It's not Latin, though it looks like it"
        />
        <ContactInfo />
        <ContactForm />
        <NewsLetter />
      </main>
      <FooterV2 />
    </>
  )
}

export default page
